using System;
using System.Collections.Generic;
using System.Reflection;
using NightVision = BSG.CameraEffects.NightVision;
using EFT;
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
        var damage = 0f;      // worn goggles with a Component Wear condition (Brutal Realistic): 0 = fine, 1 = about to break
        var cutOut = false;
        foreach (var goggles in worn)
        {
            if (!PowerSwitch.IsWorking(goggles)) continue;
            var severity = DeviceCondition.Severity(goggles);
            if (severity > 0f)
            {
                damage = Mathf.Max(damage, severity);
                cutOut |= DeviceCondition.Contact(goggles, BatteriesRechargedApi.Seed(goggles), BatteriesRechargedApi.SharedTime) < 1f;
            }
            var percent = BatteriesRechargedApi.GetBatteryPercent(goggles);
            if (percent < 0f || percent >= BatteriesRechargedApi.LowPercent) continue;
            level = Mathf.Max(level, 1f - percent / BatteriesRechargedApi.LowPercent);
            brightness = Mathf.Min(brightness, BatteriesRechargedApi.Fade(percent, BatteriesRechargedApi.Seed(goggles),
                    BatteriesRechargedApi.SharedTime, BatteriesRechargedApi.LowPercent));
        }
        DamageSeverity = damage;
        DamageCutOut = cutOut;
        // Damage is added to the battery effects, so BorkelRNVG (which reads these two values) shows it too.
        ExtraNoise = level * Plugin.LowBatteryNoise.Value + damage * ScopeDamage.MaxExtraNoise;
        Brightness = cutOut ? Mathf.Min(brightness, 0.05f) : brightness;
    }

    /// <summary>How damaged the goggles you wear are (0 = fine), and whether this is a cut-out moment. Thermal uses these relative to its own values.</summary>
    public static float DamageSeverity { get; private set; }
    public static bool DamageCutOut { get; private set; }
}

/// <summary>
/// Damaged thermal and night vision scopes (Component Wear condition): extra noise, and bursts of static or a
/// brownout, from the same loose-contact flicker as damaged lights (DeviceCondition.Contact). Only for the scope
/// you look through. A broken scope has no power, so ScopePower already blacks it out.
/// </summary>
public static class ScopeDamage
{
    public const float MaxExtraNoise = 0.6f;

    /// <summary>Extra noise to add (0 = none) and whether this is a cut-out moment. False when the scope is fine.</summary>
    public static bool Get(out float extraNoise, out bool cutOut)
    {
        extraNoise = 0f;
        cutOut = false;
        var item = Patches.ScopePower.CurrentItem;
        if (item == null || !PowerSwitch.IsWorking(item)) return false;
        var severity = DeviceCondition.Severity(item);
        if (severity <= 0f) return false;
        extraNoise = severity * MaxExtraNoise;
        cutOut = DeviceCondition.Contact(item, BatteriesRechargedApi.Seed(item), BatteriesRechargedApi.SharedTime) < 1f;
        return true;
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
    private static bool _changed, _scopeChanged;

    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(NightVision), nameof(NightVision.OnPreCull));

    [PatchPostfix]
    public static void Postfix(NightVision __instance)
    {
        if (Patches.ScopePower.IsScopeCamera(__instance))
        {
            ScopePostfix(__instance);
            return;
        }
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

    /// <summary>A night vision scope: noise and brownouts when it's damaged; the normal values come back once when it isn't.</summary>
    private static void ScopePostfix(NightVision scope)
    {
        var damaged = ScopeDamage.Get(out var noise, out var cutOut);
        if (!damaged && !_scopeChanged) return;
        if (damaged != _scopeChanged)
            Plugin.Verbose(damaged ? $"NV scope damage: noise +{noise:0.##}." : "NV scope damage: back to normal.");
        _scopeChanged = damaged;
        scope.Material.SetFloat(NoiseIntensityId, scope.NoiseIntensity + noise);
        scope.Material.SetFloat(IntensityId, scope.Intensity * (cutOut ? 0.05f : 1f));
    }
}

/// <summary>Thermal: the game sets the noise before each frame, so ours goes away on its own.</summary>
public class ThermalNoisePatch : ModulePatch
{
    private static readonly int NoiseIntensityId = Shader.PropertyToID("_NoiseIntensity");
    private static readonly int ColorCoefId = Shader.PropertyToID("_MainTexColorCoef");
    private static readonly AccessTools.FieldRef<ThermalVision, Material> MaterialRef =
        AccessTools.FieldRefAccess<ThermalVision, Material>("_material");

    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(ThermalVision), nameof(ThermalVision.SetMaterialProperties));

    [PatchPostfix]
    public static void Postfix(ThermalVision __instance)
    {
        if (Patches.ScopePower.IsScopeCamera(__instance))
        {
            ScopePostfix(__instance);
            return;
        }
        if (LowBatteryGoggles.ExtraNoise <= 0f || GoggleBlackout.Dark || !GoggleBlackout.IsMainCamera(__instance)) return;
        try
        {
            var normal = __instance.ThermalVisionUtilities.NoiseParameters.NoiseIntensity;
            var material = MaterialRef(__instance);
            var damage = LowBatteryGoggles.DamageSeverity;
            if (damage > 0f)
            {
                // Damaged thermal goggles: relative to the goggles' own noise (the same rule as thermal scopes), and a brownout in a cut-out.
                var cut = LowBatteryGoggles.DamageCutOut;
                material?.SetFloat(NoiseIntensityId, normal * (cut ? 4f : 1f + 2f * damage) + LowBatteryGoggles.ExtraNoise - damage * ScopeDamage.MaxExtraNoise);
                material?.SetFloat(ColorCoefId, __instance.ThermalVisionUtilities.ValuesCoefs.MainTexColorCoef * (cut ? 0.2f : 1f - 0.3f * damage));
                return;
            }
            material?.SetFloat(NoiseIntensityId, normal + LowBatteryGoggles.ExtraNoise);
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"Thermal noise failed: {e.Message}");
        }
    }

    /// <summary>A thermal scope: more noise, and a burst of static when it cuts out. The game resets the noise every frame.</summary>
    private static float _nextScopeLog;

    private static void ScopePostfix(ThermalVision scope)
    {
        var damaged = ScopeDamage.Get(out var noise, out var cutOut);
        if (Plugin.VerboseLog.Value && Time.unscaledTime >= _nextScopeLog)
        {
            _nextScopeLog = Time.unscaledTime + 3f;
            var item = Patches.ScopePower.CurrentItem;
            Plugin.Verbose($"Thermal scope: '{item?.ShortName.Localized() ?? "no item"}' condition {(item == null ? -1f : DeviceCondition.Condition(item)):P0}, " +
                           $"has condition {DeviceCondition.HasCondition(item)}, severity {DeviceCondition.Severity(item):0.##}, " +
                           $"damage active {damaged} (noise +{noise:0.##}, cut-out {cutOut}), game noise {scope.ThermalVisionUtilities.NoiseParameters.NoiseIntensity:0.###}, IsNoisy {scope.IsNoisy}.");
        }
        if (!damaged) return;
        try
        {
            // Relative to the scope's own values: the FLIR's noise is 2.37, so an added 0.36 could not be seen.
            var severity = noise / ScopeDamage.MaxExtraNoise;
            var normal = scope.ThermalVisionUtilities.NoiseParameters.NoiseIntensity;
            var material = MaterialRef(scope);
            material?.SetFloat(NoiseIntensityId, normal * (cutOut ? 4f : 1f + 2f * severity));
            // A cut-out is a brownout: the picture collapses. Damage also dims it a little.
            material?.SetFloat(ColorCoefId, scope.ThermalVisionUtilities.ValuesCoefs.MainTexColorCoef * (cutOut ? 0.2f : 1f - 0.3f * severity));
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"Thermal scope damage failed: {e.Message}");
        }
    }
}
