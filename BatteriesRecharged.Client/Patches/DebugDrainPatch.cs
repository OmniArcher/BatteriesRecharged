using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using EFT;
using EFT.InventoryLogic;
using EFT.UI;
using HarmonyLib;
using SPT.Common.Http;
using SPT.Reflection.Patching;

namespace BatteriesRecharged.Client.Patches;

/// <summary>
/// DEBUG: adds "DEBUG: DRAIN BATTERY" to a battery's right-click menu, when turned on in the F12 menu.
/// Also works on wireless devices (earbuds, TEP-300, FLIR RS-32, MP-155 Ultima, Cyclone Shakhin): their sealed
/// cell is locked inside the device and can't be right-clicked on its own, so right-clicking the device drains it.
///
/// The game builds a fresh list of menu actions every time you right-click an item
/// (ItemUiContext.GetItemContextInteractions). Besides its fixed actions it supports "dynamic" ones:
/// a label and a function to call. After the list is built, we add ours for batteries.
///
/// Clicking it sets the charge to 0 in two places:
///  - the game's own copy of the item, so you see it straight away
///  - the server's copy (your profile), through our debug web route, so it sticks and the server charges it
/// </summary>
public class DebugDrainPatch : ModulePatch
{
    private const string InteractionKey = "DEBUG: DRAIN BATTERY";

    // The same battery IDs as the server mod's: our 7 new batteries plus vanilla AA and D.
    private static readonly HashSet<string> BatteryIds = new HashSet<string>
    {
        "c6a9333ec824665bb8fea284", // CR123A
        "2ce3df847bd3dfb42dcb699a", // CR2032
        "11b5e7e0198a55a24fce9c0b", // AAA
        "9fecfae334987a86add19da4", // RCR123A
        "5095364572822821c3033f4c", // NiMH AA
        "9977d5ed2db0e2369915f8b7", // NiMH AAA
        "446f69514b50fb543d2cfbaf", // 18650
        "5672cb124bdc2d1a0f8b4568", // AA (vanilla)
        "5672cb304bdc2dc2088b456a", // D (vanilla)
        Multimeter.Id,              // the multimeter (to test "NO POWER")
    };

    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(ItemUiContext), nameof(ItemUiContext.GetItemContextInteractions));

    [PatchPostfix]
    public static void Postfix(ItemContext itemContext, ContextInteractions<EItemInfoButton> __result)
    {
        if (__result == null) return;
        var item = itemContext?.Item;
        if (!TryGetDrainable(item, out var chargeItem, out var charge)) return;
        if (__result._dynamicInteractions.ContainsKey(InteractionKey)) return;

        // method_2 is the game's "add a dynamic action" (its real name was lost to obfuscation): id, label, what to do.
        __result.method_2("batteriesrecharged_debug_drain", InteractionKey, () => Drain(item, chargeItem, charge));
    }

    /// <summary>
    /// Is the debug option on (and allowed by the server), and is this one of our batteries, or a wireless device
    /// with a sealed cell? chargeItem is the item that actually holds the charge (the battery itself, or the
    /// device's sealed cell). Also used by MitCompat.
    /// </summary>
    internal static bool TryGetDrainable(Item item, out Item chargeItem, out ResourceComponent charge)
    {
        chargeItem = null;
        charge = null;
        if (!Plugin.DebugDrainOption.Value) return false;
        if (ServerSettings.Get()?.AllowClientTestSettings != true) return false; // locked by the server (allowClientTestSettings)
        if (item == null) return false;

        if (BatteryIds.Contains(item.TemplateId.ToString())) chargeItem = item;
        else if (Power.IsWireless(item)) chargeItem = Power.BatterySlot(item)?.ContainedItem;

        return chargeItem != null && chargeItem.TryGetItemComponent(out charge);
    }

    /// <summary>displayItem is what you right-clicked (refreshed so the UI updates); chargeItem holds the charge.</summary>
    internal static void Drain(Item displayItem, Item chargeItem, ResourceComponent charge)
    {
        charge.Value = 0f;
        displayItem.RaiseRefreshEvent(); // redraw the item so the new number shows
        if (chargeItem != displayItem) chargeItem.RaiseRefreshEvent();

        var itemId = chargeItem.Id.ToString();
        var json = $"{{\"itemId\":\"{itemId}\",\"value\":0}}";
        // Send it in the background so the game doesn't freeze while waiting for the server.
        Task.Run(async () =>
        {
            try
            {
                var reply = await RequestHandler.PostJsonAsync("/batteriesrecharged/debug/setcharge", json);
                Plugin.Log.LogInfo($"Debug drain {displayItem.LocalizedName()} ({itemId}): server says {reply}");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Debug drain: couldn't reach the server: {e.Message}");
            }
        });
    }
}
