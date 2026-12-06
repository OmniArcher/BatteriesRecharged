using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Comfort.Common;
using EFT;
using EFT.Communications;
using EFT.InventoryLogic;
using EFT.UI;
using HarmonyLib;
using SPT.Common.Http;
using SPT.Reflection.Patching;
using UnityEngine;

namespace BatteriesRecharged.Client.Patches;

/// <summary>
/// "ON" / "OFF" in the right-click menu of flashlights, lasers and tactical devices (and goggles, headsets, scopes and
/// red dots, see PowerSwitch).
///
/// The game already has these two buttons, but only for goggles and the like (items with a TogglableComponent).
/// Lights have a LightComponent instead, so for those:
///  1. LightButtonsPatch:       the item offers the two buttons
///  2. LightButtonActivePatch:  only the one that makes sense is shown, only on your own items, and only where it belongs
///  3. LightButtonRunPatch:     clicking it runs our toggle
/// </summary>
public static class LightToggle
{
    private static readonly AccessTools.FieldRef<Player, IEnumerable<TacticalComboVisualController>> HelmetLights =
        AccessTools.FieldRefAccess<Player, IEnumerable<TacticalComboVisualController>>("_helmetLightControllers");

    /// <summary>The item's light, if it's one of our powered devices. Null for everything else.</summary>
    public static LightComponent LightOf(Item item)
    {
        var light = item?.GetItemComponent<LightComponent>();
        return light != null && Power.BatterySlot(item) != null ? light : null;
    }

    public static void Toggle(Item item, LightComponent light)
    {
        var turnOn = !light.IsActive;
        if (turnOn && !Power.IsPowered(item))
        {
            if (Plugin.DeadMessages.Value) NotificationManager.DisplayWarningNotification($"{item.ShortName.Localized()}: {Power.NoPowerText(item)}");
            return;
        }

        var state = new LightsState { Id = item.Id.ToString(), IsActive = turnOn, LightMode = light.SelectedMode };
        var player = Singleton<GameWorld>.Instance?.MainPlayer;

        if (player != null && player.HandsController is Player.FirearmController firearm &&
            firearm.Item.GetAllItems().Contains(item))
        {
            // On the weapon in your hands: the game's own switch, which is also sent to other players.
            firearm.SetLightsState(new[] { state }, force: true);
        }
        else
        {
            light.SetLightState(state);
            // Update the beam of any model showing this light (helmet, weapon on your back...).
            foreach (var controller in UnityEngine.Object.FindObjectsOfType<TacticalComboVisualController>())
                if (controller.LightMod == light) controller.UpdateBeams(player != null && player.IsYourPlayer);
            if (player != null && HelmetLights(player)?.Any(c => c != null && c.LightMod == light) == true)
                player.SendHeadlightsPacket(isSilent: false);
        }
        item.RaiseRefreshEvent(); // redraw the item, so its power icon changes

        // In a raid the whole profile is saved at the end. Out of raid the server has to be told.
        var world = Singleton<GameWorld>.Instance;
        if (world == null || world is HideoutGameWorld) SaveOnServer(item, turnOn, light.SelectedMode);
    }

    private static void SaveOnServer(Item item, bool on, int mode)
    {
        var json = $"{{\"itemId\":\"{item.Id}\",\"on\":{(on ? "true" : "false")},\"mode\":{mode}}}";
        Task.Run(async () =>
        {
            try
            {
                var reply = await RequestHandler.PostJsonAsync("/batteriesrecharged/setlight", json);
                if (reply != "OK") Plugin.Log.LogWarning($"Light switch not saved, server says: {reply}");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Light switch not saved, couldn't reach the server: {e.Message}");
            }
        });
    }
}

/// <summary>1. Lights, scopes and red dots offer the game's Turn On / Turn Off buttons. (All are weapon mods, so Mod's list is the one.)</summary>
public class LightButtonsPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.DeclaredPropertyGetter(typeof(Mod), nameof(Mod.ItemInteractionButtons));

    [PatchPostfix]
    public static void Postfix(Mod __instance, ref IEnumerable<EItemInfoButton> __result)
    {
        if (LightToggle.LightOf(__instance) == null && !PowerSwitch.HasSwitch(__instance)) return;
        __result = __result.Concat(new[] { EItemInfoButton.TurnOn, EItemInfoButton.TurnOff }).Distinct().ToList();
    }
}

/// <summary>1b. The same for headsets, which are equipment instead of mods.</summary>
public class HeadsetButtonsPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.DeclaredPropertyGetter(typeof(Equipment), nameof(Equipment.ItemInteractionButtons));

    [PatchPostfix]
    public static void Postfix(Equipment __instance, ref IEnumerable<EItemInfoButton> __result)
    {
        if (!(__instance is Headphones) || !PowerSwitch.HasSwitch(__instance)) return;
        __result = __result.Concat(new[] { EItemInfoButton.TurnOn, EItemInfoButton.TurnOff }).Distinct().ToList();
    }
}

/// <summary>
/// 2. Which of "Turn On" / "Turn Off" is shown, and where:
///  - lights: on the device, as its power switch
///  - goggles, headsets, scopes, red dots: on the device, as its power switch
///  - goggles' flip up / down (the game's own meaning of these buttons): only on the base of the mount. The game shows
///    it on the helmet and every part of the mount.
/// </summary>
public class LightButtonActivePatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(ItemContextInteractionsSwitcher), nameof(ItemContextInteractionsSwitcher.IsActive));

    [PatchPostfix]
    public static void Postfix(ItemContextInteractionsSwitcher __instance, EItemInfoButton button, ref bool __result)
    {
        if (button != EItemInfoButton.TurnOn && button != EItemInfoButton.TurnOff) return;
        var item = __instance._item;
        var mine = __instance.Examined && __instance.IsOwnedByPlayer;

        var light = LightToggle.LightOf(item);
        if (light != null)
            __result = mine && light.IsActive == (button == EItemInfoButton.TurnOff);
        else if (PowerSwitch.HasSwitch(item))
            __result = mine && PowerSwitch.IsOn(item) == (button == EItemInfoButton.TurnOff);
        else if (__result && GogglePower.IsGoggles(__instance.Togglable?.Item) &&
                 GogglePower.FlipBase(__instance.Togglable.Item) != item)
            __result = false;
    }
}

/// <summary>3. The game's Turn On / Turn Off action (its name was lost to obfuscation): for our devices, run ours.</summary>
public class LightButtonRunPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(BaseItemContextInteractions), nameof(BaseItemContextInteractions.method_31));

    [PatchPrefix]
    public static bool Prefix(BaseItemContextInteractions __instance)
    {
        var item = __instance.Item;
        var light = LightToggle.LightOf(item);
        var ourSwitch = light == null && PowerSwitch.HasSwitch(item);
        if (light == null && !ourSwitch) return true; // not ours: the game's own flip
        try
        {
            if (ourSwitch) PowerSwitch.Toggle(item);
            else LightToggle.Toggle(item, light);
            __instance.method_0(); // the game does this after its own toggle: redraw the menu
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"Power toggle failed: {e}");
        }
        return false;
    }
}

/// <summary>
/// The buttons' wording. The game's text for Turn On / Turn Off is "FLIP DOWN" / "FLIP UP"; on our devices,
/// where they're a power switch, they should say On / Off.
/// </summary>
public static class PowerButtonNames
{
    private static readonly Dictionary<EItemInfoButton, string> Names = new Dictionary<EItemInfoButton, string>
    {
        [EItemInfoButton.TurnOn] = "On",
        [EItemInfoButton.TurnOff] = "Off",
    };

    /// <summary>Our button names for this item, or null for the game's own.</summary>
    public static Dictionary<EItemInfoButton, string> For(Item item) =>
        LightToggle.LightOf(item) != null || PowerSwitch.HasSwitch(item) ? Names : null;
}

/// <summary>Wording in the right-click menu: the game has one list of custom names that it reuses for every item.</summary>
public class ContextMenuNamesPatch : ModulePatch
{
    private static readonly AccessTools.FieldRef<ItemUiContext, Dictionary<EItemInfoButton, string>> NamesRef =
        AccessTools.FieldRefAccess<ItemUiContext, Dictionary<EItemInfoButton, string>>("_contextMenuCustomNames");

    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(ItemUiContext), nameof(ItemUiContext.ShowContextMenu));

    [PatchPrefix]
    public static void Prefix(ItemUiContext __instance, ItemContext itemContext)
    {
        var names = NamesRef(__instance);
        names.Remove(EItemInfoButton.TurnOn);
        names.Remove(EItemInfoButton.TurnOff);
        var ours = PowerButtonNames.For(itemContext?.Item);
        if (ours == null) return;
        foreach (var pair in ours) names[pair.Key] = pair.Value;
    }
}

/// <summary>Wording in the inspect window's buttons, which ask the interactions for their custom names.</summary>
public class InspectButtonNamesPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.PropertyGetter(typeof(ContextInteractions<EItemInfoButton>), nameof(ContextInteractions<EItemInfoButton>.CustomNames));

    [PatchPostfix]
    public static void Postfix(ContextInteractions<EItemInfoButton> __instance, ref Dictionary<EItemInfoButton, string> __result)
    {
        if (__result == null && __instance is BaseItemContextInteractions interactions)
            __result = PowerButtonNames.For(interactions.Item);
    }
}

/// <summary>Goggles that aren't on a mount have no mount base to flip, so they get the flip entry themselves.</summary>
public class GoggleFlipPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(ItemUiContext), nameof(ItemUiContext.GetItemContextInteractions));

    [PatchPostfix]
    public static void Postfix(ItemUiContext __instance, ItemContext itemContext, ContextInteractions<EItemInfoButton> __result)
    {
        var item = itemContext?.Item;
        if (__result == null || !GogglePower.IsGoggles(item) || GogglePower.FlipBase(item) != item) return;
        if (!(__result is BaseItemContextInteractions interactions) || !interactions._contextInteractionsSwitcher.IsOwnedByPlayer) return; // only your own
        var switcher = item.GetItemComponent<TogglableComponent>();
        if (switcher == null) return;

        var label = switcher.On ? "Flip up" : "Flip down";
        if (__result._dynamicInteractions.ContainsKey(label)) return;
        __result.method_2("batteriesrecharged_flip", label, () => { _ = __instance.ToggleItem(switcher); });
    }
}

/// <summary>
/// A light with no power never shows its beam, whatever its switch says.
///
/// Every light model draws its beam in TacticalComboVisualController.UpdateBeams, from the switch position alone:
/// on the ground (dropped devices were still shining), on helmets and on weapons. Afterwards, if the device has no
/// power, we show its "off" state instead.
/// </summary>
public class DeadLightBeamPatch : ModulePatch
{
    private static readonly AccessTools.FieldRef<TacticalComboVisualController, Transform> OffPart =
        AccessTools.FieldRefAccess<TacticalComboVisualController, Transform>("_disabledTransform");
    private static readonly AccessTools.FieldRef<TacticalComboVisualController, List<Transform>> BeamParts =
        AccessTools.FieldRefAccess<TacticalComboVisualController, List<Transform>>("_ligthbeamsTransforms");

    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(TacticalComboVisualController), nameof(TacticalComboVisualController.UpdateBeams));

    [PatchPostfix]
    public static void Postfix(TacticalComboVisualController __instance)
    {
        LowBatteryEffects.Seen(__instance); // bots' and dropped lights get the low battery and damage flicker too
        var light = __instance.LightMod;
        if (light == null || !light.IsActive || Power.IsPowered(light.Item)) return;
        var off = OffPart(__instance);
        if (off != null) off.gameObject.SetActive(true);
        foreach (var beam in BeamParts(__instance))
            if (beam != null) beam.gameObject.SetActive(false);
    }
}
