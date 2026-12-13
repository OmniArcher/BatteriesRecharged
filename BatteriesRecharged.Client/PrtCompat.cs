using System;
using System.Reflection;
using BepInEx.Bootstrap;
using EFT.InventoryLogic;
using HarmonyLib;

namespace BatteriesRecharged.Client;

/// <summary>
/// S&amp;M PRT (com.suomi.makshepard.smprt) adds portable radios. It powers them only with the battery mod it knows
/// (BatteriesNotIncluded); with any other, its radios are always on and never use batteries.
/// Our server gives each radio a "mod_battery" slot (BatteryDefinitions.Radios). This class makes PRT use that slot:
///
///  - IsBatterySlotPostfix: PRT finds battery slots by their filter (the game's AA, D and "rechargeable battery").
///    Our CR123A is our own item, so PRT would not see a CR123A radio's slot. Now it sees our slot by its name.
///    With that, PRT itself shuts the radio off with "Batteries needed" or "Battery dead", and warns at 15%.
///  - BatteryModPresentPostfix: PRT shows its HUD battery readout and the "linked search" button on radios only
///    when it sees a battery mod. Now it sees one.
///  - SkipPrefix on PRT's tile badge: it would print "73/100" on the radio's cell, which the realistic charge option
///    must hide. Our own cells show nothing for devices, so the radio's cell does the same.
///  - ChargeReadoutPostfix: PRT's HUD battery readout is hidden while the realistic charge option is on.
///  - ActiveRadio: the radio drains (BatteryDrainer.DrainRadio) while PRT has it switched on.
///
/// Soft: nothing here is referenced at compile time. If one PRT member is missing (a new PRT version), the compat
/// switches itself off with one log line, and PRT's radios work as they do without a battery mod.
/// </summary>
internal static class PrtCompat
{
    public const string Guid = "com.suomi.makshepard.smprt";

    private static object _plugin;
    private static FieldInfo _radioOn;
    private static Func<Item> _findActiveRadio;

    public static bool Active { get; private set; }

    public static void Apply(Harmony harmony)
    {
        if (!Chainloader.PluginInfos.TryGetValue(Guid, out var info) || info.Instance == null) return;
        try
        {
            _plugin = info.Instance;
            var pluginType = _plugin.GetType();
            var asm = pluginType.Assembly;
            var tiers = asm.GetType("RadioMod.Client.TierAttributePatch", true);
            var icon = asm.GetType("RadioMod.Client.BatteryIconIndicatorPatch", true);

            _radioOn = AccessTools.Field(pluginType, "_radioOn") ?? throw new MissingFieldException("_radioOn");
            var find = AccessTools.Method(pluginType, "FindActiveRadioItem", Type.EmptyTypes) ?? throw new MissingMethodException("FindActiveRadioItem");
            _findActiveRadio = (Func<Item>)Delegate.CreateDelegate(typeof(Func<Item>), _plugin, find);
            var isBatterySlot = AccessTools.Method(pluginType, "IsBatterySlot", new[] { typeof(Slot) }) ?? throw new MissingMethodException("IsBatterySlot");
            var present = AccessTools.Method(tiers, "IsBatteryModPresent") ?? throw new MissingMethodException("IsBatteryModPresent");
            var badge = AccessTools.Method(icon, "UpdateInfoPostfix") ?? throw new MissingMethodException("UpdateInfoPostfix");
            var readout = AccessTools.Method(pluginType, "TryGetRadioBatteryCharge") ?? throw new MissingMethodException("TryGetRadioBatteryCharge");

            harmony.Patch(isBatterySlot, postfix: new HarmonyMethod(typeof(PrtCompat), nameof(IsBatterySlotPostfix)));
            harmony.Patch(present, postfix: new HarmonyMethod(typeof(PrtCompat), nameof(BatteryModPresentPostfix)));
            harmony.Patch(badge, prefix: new HarmonyMethod(typeof(PrtCompat), nameof(SkipPrefix)));
            harmony.Patch(readout, postfix: new HarmonyMethod(typeof(PrtCompat), nameof(ChargeReadoutPostfix)));

            Active = true;
            Plugin.Log.LogInfo($"S&M PRT {info.Metadata.Version} found: its radios now use our batteries.");
        }
        catch (Exception e)
        {
            Active = false;
            harmony.UnpatchSelf();
            Plugin.Log.LogWarning($"S&M PRT compat off (unknown PRT version {info.Metadata.Version}): {e.Message}");
        }
    }

    /// <summary>The radio PRT has switched on right now, or null (PRT off, not installed, or no radio on).</summary>
    public static Item ActiveRadio()
    {
        if (!Active) return null;
        try
        {
            return _radioOn.GetValue(_plugin) is true ? _findActiveRadio() : null;
        }
        catch (Exception e)
        {
            Plugin.Verbose($"S&M PRT: active radio lookup failed: {e.Message}");
            return null;
        }
    }

    private static void IsBatterySlotPostfix(Slot slot, ref bool __result)
    {
        if (!__result && slot != null && slot.ID == Power.SlotName) __result = true;
    }

    private static void BatteryModPresentPostfix(ref bool __result) => __result = true;

    private static bool SkipPrefix() => false;

    private static void ChargeReadoutPostfix(ref bool __result)
    {
        if (Plugin.ChargeHidden) __result = false;
    }
}
