using System.Collections.Generic;
using System.Reflection;
using EFT.InventoryLogic;
using EFT.Visual;
using HarmonyLib;
using SPTushonka.Reflection.Patching;

namespace BatteriesRecharged.Client.Patches;

/// <summary>
/// NVGs have a small light on their model (NightVisionDevice), which the game switches on as soon as they're flipped
/// down. Dead goggles shouldn't glow, so we keep a list of NVG models and switch the light off on dead ones.
/// </summary>
public static class GoggleLights
{
    private static NightVisionComponent ComponentRef(NightVisionDevice x) => x._nightVision;

    internal static readonly HashSet<NightVisionDevice> Devices = new HashSet<NightVisionDevice>();

    /// <summary>Every frame, after the game's own updates and before drawing, so not even one frame glows.</summary>
    public static void Refresh()
    {
        Devices.RemoveWhere(d => d == null); // destroyed models (Deinit shares its code with other classes, so it is not patched)
        foreach (var device in Devices)
        {
            var nightVision = ComponentRef(device);
            if (device._light == null || nightVision?.Togglable == null || !nightVision.Togglable.On) continue;
            var powered = PowerSwitch.IsWorking(nightVision.Item);
            if (device._light.enabled != powered) device._light.enabled = powered;
        }
    }
}

/// <summary>An NVG model was set up: start watching its light.</summary>
public class GoggleLightInitPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.DeclaredMethod(typeof(NightVisionDevice), nameof(NightVisionDevice.Init));

    [PatchPostfix]
    public static void Postfix(NightVisionDevice __instance) => GoggleLights.Devices.Add(__instance);
}
