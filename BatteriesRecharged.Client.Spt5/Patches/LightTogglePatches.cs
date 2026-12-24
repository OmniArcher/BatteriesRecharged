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
using SPTushonka.Common.Http;
using SPTushonka.Reflection.Patching;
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
    private static Il2CppSystem.Collections.Generic.IEnumerable<TacticalComboVisualController> HelmetLights(Player x) => x._helmetLightControllers;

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
        if (world == null || world is HideoutGameWorld) SaveOnServer(new[] { Json(item, turnOn, light.SelectedMode) });
    }

    /// <summary>Switches these lights off together (StoredDevices), without a message or the weapon switch sound.</summary>
    internal static void SwitchOff(List<LightComponent> lights)
    {
        var ids = new HashSet<string>();
        foreach (var light in lights)
        {
            light.SetLightState(new LightsState { Id = light.Item.Id.ToString(), IsActive = false, LightMode = light.SelectedMode });
            ids.Add(light.Item.Id.ToString());
        }
        // Models that still show one of them (a body, a weapon that is about to go).
        foreach (var model in LowBatteryEffects.SeenLights.ToList())
            if (model != null && model.LightMod?.Item != null && ids.Contains(model.LightMod.Item.Id.ToString())) model.UpdateBeams(false);
        foreach (var light in lights) light.Item.RaiseRefreshEvent();

        var world = Singleton<GameWorld>.Instance;
        if (world == null || world is HideoutGameWorld)
            SaveOnServer(lights.Select(l => Json(l.Item, false, l.SelectedMode)).ToArray());
    }

    private static string Json(Item item, bool on, int mode) =>
        $"{{\"itemId\":\"{item.Id}\",\"on\":{(on ? "true" : "false")},\"mode\":{mode}}}";

    private static void SaveOnServer(string[] requests)
    {
        Task.Run(async () =>
        {
            try
            {
                foreach (var json in requests)
                {
                    var reply = await RequestHandler.PostJsonAsync("/batteriesrecharged/setlight", json);
                    if (reply != "OK") Plugin.Log.LogWarning($"Light switch not saved, server says: {reply}");
                }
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
    // The shared code is only the call that Magazine makes to this same getter, so every caller is a Mod.
#pragma warning disable SPT0003
    protected override MethodBase GetTargetMethod() =>
        AccessTools.DeclaredPropertyGetter(typeof(Mod), nameof(Mod.ItemInteractionButtons));
#pragma warning restore SPT0003

    [PatchPostfix]
    public static void Postfix(Mod __instance, ref Il.IEnumerable<EItemInfoButton> __result)
    {
        if (LightToggle.LightOf(__instance) == null && !PowerSwitch.HasSwitch(__instance)) return;
        __result = __result.Concat(new[] { EItemInfoButton.TurnOn, EItemInfoButton.TurnOff }).Distinct().ToIl2CppList();
    }
}

/// <summary>1b. The same for headsets, which are equipment instead of mods.</summary>
public class HeadsetButtonsPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.DeclaredPropertyGetter(typeof(Equipment), nameof(Equipment.ItemInteractionButtons));

    [PatchPostfix]
    public static void Postfix(Equipment __instance, ref Il.IEnumerable<EItemInfoButton> __result)
    {
        if (!(__instance is Headphones) || !PowerSwitch.HasSwitch(__instance)) return;
        __result = __result.Concat(new[] { EItemInfoButton.TurnOn, EItemInfoButton.TurnOff }).Distinct().ToIl2CppList();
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
            __result = mine && light.IsActive == (button == EItemInfoButton.TurnOff) && (light.IsActive || !StoredDevices.IsStored(item));
        else if (PowerSwitch.HasSwitch(item))
            __result = mine && PowerSwitch.IsOn(item) == (button == EItemInfoButton.TurnOff) &&
                       (PowerSwitch.IsOn(item) || !StoredDevices.IsStored(item)); // no "On" for a device that is put away
        else if (__result && GogglePower.IsGoggles(__instance.Togglable?.Item) &&
                 GogglePower.FlipBase(__instance.Togglable.Item) != item)
            __result = false;
    }
}

/// <summary>
/// 3. The game's Turn On / Turn Off action: for our devices, run ours.
/// Not a patch on ToggleItem: in 5.0 that is compiled into this method, so nothing calls it and a patch never runs.
/// </summary>
public class LightButtonRunPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.DeclaredMethod(typeof(BaseItemContextInteractions), nameof(BaseItemContextInteractions.ExecuteInteractionInternal));

    [PatchPrefix]
    public static bool Prefix(BaseItemContextInteractions __instance, EItemInfoButton interaction)
    {
        if (interaction != EItemInfoButton.TurnOn && interaction != EItemInfoButton.TurnOff) return true;
        var item = __instance.Item;
        var light = LightToggle.LightOf(item);
        var ourSwitch = light == null && PowerSwitch.HasSwitch(item);
        if (light == null && !ourSwitch) return true; // not ours: the game's own flip
        try
        {
            FirstRun.Log($"menu On / Off: {(ourSwitch ? "device switch" : "light")}.");
            if (ourSwitch) PowerSwitch.Toggle(item);
            else LightToggle.Toggle(item, light);
            __instance.RequestRedrawForItem(); // the game does this after its own toggle: redraw the menu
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
    private static Il2CppSystem.Collections.Generic.Dictionary<EItemInfoButton, string> NamesRef(ItemUiContext x) => x._contextMenuCustomNames;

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
        __result.AddDynamicInteraction("batteriesrecharged_flip", label, new Action(() => { _ = __instance.ToggleItem(switcher); }));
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
    private static Transform OffPart(TacticalComboVisualController x) => x._disabledTransform;
    private static Il2CppSystem.Collections.Generic.List<Transform> BeamParts(TacticalComboVisualController x) => x._ligthbeamsTransforms;

    // The other copy is for players of a network game (Fika), which this build does not support yet.
#pragma warning disable SPT0002
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(TacticalComboVisualController), nameof(TacticalComboVisualController.UpdateBeams));
#pragma warning restore SPT0002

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
