using System;
using System.Collections.Generic;
using System.Reflection;
using NightVision = BSG.CameraEffects.NightVision;
using EFT.InventoryLogic;
using HarmonyLib;
using SPT.Reflection.Patching;
using UnityEngine;

namespace BatteriesRecharged.Client;

/// <summary>
/// NVGs and thermal goggles get worse when their battery is low (below 15%):
///  - More noise. It is ADDED to the normal noise, because the normal noise of most NVGs is tiny (PVS-14: 0.02).
///    At 15% nothing is added; at 0% the full "Low battery noise" amount from the F12 menu is added.
///  - Night vision only: a darker picture (the tube loses gain), and below 5% short brownouts. This uses the same
///    numbers as the lights (BatteriesRechargedApi.GetBrightness), so "Light dimming and flicker" and
///    "Lowest light brightness" in the F12 menu also control it.
/// Like GoggleBlackout, this only changes the main camera's effects.
/// </summary>
public static class LowBatteryGoggles
{
    /// <summary>Noise to add to the normal noise. 0 = normal.</summary>
    public static float ExtraNoise { get; private set; }

    /// <summary>Night vision brightness: multiply the normal brightness by it. 1 = normal. Includes the flicker.</summary>
    public static float Brightness { get; private set; } = 1f;

    /// <summary>Called every frame with the goggles you wear.</summary>
    public static void Set(List<Item> worn)
    {
        var level = 0f; // 0 at 15% charge or more, 1 at 0%
        var brightness = 1f;
        foreach (var goggles in worn)
        {
            if (!PowerSwitch.IsWorking(goggles)) continue;
            var percent = BatteriesRechargedApi.GetBatteryPercent(goggles);
            if (percent < 0f || percent >= BatteriesRechargedApi.LowPercent) continue;
            level = Mathf.Max(level, 1f - percent / BatteriesRechargedApi.LowPercent);
            brightness = Mathf.Min(brightness, BatteriesRechargedApi.Fade(percent, BatteriesRechargedApi.Seed(goggles),
                    BatteriesRechargedApi.SharedTime, BatteriesRechargedApi.LowPercent));
        }
        ExtraNoise = level * Plugin.LowBatteryNoise.Value;
        Brightness = brightness;
    }
}

/// <summary>
/// Night vision: more noise and a darker picture. The game only sets these when the goggles are switched, so we set
/// them every frame while the battery is low, and put the normal values back once when it isn't.
/// </summary>
public class NightVisionNoisePatch : ModulePatch
{
    private static readonly int NoiseIntensityId = Shader.PropertyToID("_NoiseIntensity");
    private static readonly int IntensityId = Shader.PropertyToID("_Intensity");
    private static bool _changed;

    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(NightVision), nameof(NightVision.OnPreCull));

    [PatchPostfix]
    public static void Postfix(NightVision __instance)
    {
        if (GoggleBlackout.Dark || !GoggleBlackout.IsMainCamera(__instance)) return;
        var low = LowBatteryGoggles.ExtraNoise > 0f || LowBatteryGoggles.Brightness < 1f;
        if (!low && !_changed) return;
        if (low != _changed)
            Plugin.Verbose(low
                ? $"NV low battery: noise {__instance.NoiseIntensity:0.###} + {LowBatteryGoggles.ExtraNoise:0.##}, brightness x{LowBatteryGoggles.Brightness:0.##}."
                : "NV low battery: back to normal.");
        _changed = low;
        __instance.Material.SetFloat(NoiseIntensityId, __instance.NoiseIntensity + LowBatteryGoggles.ExtraNoise);
        __instance.Material.SetFloat(IntensityId, __instance.Intensity * LowBatteryGoggles.Brightness);
    }
}

/// <summary>Thermal: the game sets the noise before each frame, so ours goes away on its own.</summary>
public class ThermalNoisePatch : ModulePatch
{
    private static readonly int NoiseIntensityId = Shader.PropertyToID("_NoiseIntensity");
    private static readonly AccessTools.FieldRef<ThermalVision, Material> MaterialRef =
        AccessTools.FieldRefAccess<ThermalVision, Material>("_material");

    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(ThermalVision), nameof(ThermalVision.SetMaterialProperties));

    [PatchPostfix]
    public static void Postfix(ThermalVision __instance)
    {
        if (LowBatteryGoggles.ExtraNoise <= 0f || GoggleBlackout.Dark || !GoggleBlackout.IsMainCamera(__instance)) return;
        try
        {
            var normal = __instance.ThermalVisionUtilities.NoiseParameters.NoiseIntensity;
            MaterialRef(__instance)?.SetFloat(NoiseIntensityId, normal + LowBatteryGoggles.ExtraNoise);
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"Thermal noise failed: {e.Message}");
        }
    }
}
