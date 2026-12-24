using System;
using System.Collections.Generic;
using System.Reflection;
using BatteriesRecharged.Client.Patches;
using EFT.CameraControl;
using HarmonyLib;
using SPTushonka.Reflection.Patching;
using UnityEngine;
using StackNightVision = RenderStackStructure.ImageEffects.NightVisionStructure.NightVision;
using StackThermal = RenderStackStructure.ThermalVisionStructure.ThermalVisionRenderer;

namespace BatteriesRecharged.Client;

/// <summary>
/// The SPT 5.0 game draws night vision and thermal with its new render stack (RenderStack.dll), for the main camera
/// and for the scope camera. The old NightVision / ThermalVision components (GoggleBlackout, LowBatteryGoggles) are
/// not used then, so dead goggles kept their picture. The patches here change the materials of the new effects:
///  - no power: black colour / black palette, no noise;
///  - low battery or damage: more noise, less brightness.
/// The values the game wants stay in the effect itself. We only write to its material, so we can always put them back.
/// </summary>
public static class RenderStackVision
{
    public enum View { Other, Main, Scope }

    public static View ViewOf(Camera camera)
    {
        if (camera == null) return View.Other;
        if (camera == CameraManager.Instance?.Camera) return View.Main;
        return camera == ScopePower.ScopeCamera ? View.Scope : View.Other;
    }

    /// <summary>Must this view be black?</summary>
    public static bool IsDark(View view) =>
        view == View.Main ? GoggleBlackout.Dark : view == View.Scope && ScopePower.IsDark;
}

/// <summary>Night vision (goggles and scopes): black without power, noisy and dim with a low battery.</summary>
public class StackNightVisionPatch : ModulePatch
{
    private static readonly HashSet<IntPtr> Changed = []; // effects whose material has our values now

    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(StackNightVision), nameof(StackNightVision.Render));

    // Before and after: the game can set the material inside Render, or only when the goggles are switched.
    [PatchPrefix]
    public static void Prefix(StackNightVision __instance) => Apply(__instance);

    [PatchPostfix]
    public static void Postfix(StackNightVision __instance) => Apply(__instance);

    private static void Apply(StackNightVision effect)
    {
        try
        {
            var view = RenderStackVision.ViewOf(effect._camera);
            if (view == RenderStackVision.View.Other) return;
            var dark = RenderStackVision.IsDark(view);

            float noise = 0f, brightness = 1f;
            if (view == RenderStackVision.View.Main)
            {
                noise = LowBatteryGoggles.ExtraNoise;
                brightness = LowBatteryGoggles.Brightness;
            }
            else if (ScopeDamage.Get(out var scopeNoise, out var cutOut))
            {
                noise = scopeNoise;
                brightness = cutOut ? 0.05f : 1f;
            }

            var change = dark || noise > 0f || brightness < 1f;
            if (!change && !Changed.Contains(effect.Pointer)) return;
            var material = effect._material;
            if (material == null) return;

            material.SetColor(StackNightVision.ColorId, dark ? Color.black : effect.CurrentColor);
            material.SetFloat(StackNightVision.IntensityId, dark ? 0f : effect.Intensity * brightness);
            material.SetFloat(StackNightVision.NoiseIntensityId, dark ? 0f : effect.NoiseIntensity + noise);

            if (change) Changed.Add(effect.Pointer);
            else Changed.Remove(effect.Pointer);
            FirstRun.Log($"night vision {view}: {(dark ? "black, no power" : change ? "low battery or damage" : "normal again")}.");
        }
        catch (Exception e)
        {
            FirstRun.Log($"night vision change failed: {e.Message}");
        }
    }
}

/// <summary>Thermal (goggles and scopes): what the two thermal patches below do.</summary>
public static class StackThermalVision
{
    private static readonly HashSet<IntPtr> Changed = [];
    private static bool _restoring;

    private static Texture2D _black;
    private static Texture2D Black
    {
        get
        {
            if (_black != null) return _black;
            // Opaque: Unity's built-in black texture is transparent. HideAndDontSave: keep it over a scene change.
            _black = new Texture2D(4, 4, TextureFormat.RGBA32, false)
                { wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
            for (var x = 0; x < 4; x++)
                for (var y = 0; y < 4; y++)
                    _black.SetPixel(x, y, Color.black);
            _black.Apply();
            return _black;
        }
    }

    public static void Apply(StackThermal renderer)
    {
        if (_restoring) return;
        try
        {
            var view = RenderStackVision.ViewOf(renderer._featureContext?.Camera);
            if (view == RenderStackVision.View.Other) return;
            var state = renderer._activeState;
            var material = renderer._material;
            if (state == null || material == null) return;

            var dark = RenderStackVision.IsDark(view);
            float addNoise = 0f, damage = 0f;
            var cutOut = false;
            if (view == RenderStackVision.View.Main)
            {
                damage = LowBatteryGoggles.DamageSeverity;
                cutOut = LowBatteryGoggles.DamageCutOut;
                addNoise = Mathf.Max(0f, LowBatteryGoggles.ExtraNoise - damage * ScopeDamage.MaxExtraNoise);
            }
            else if (ScopeDamage.Get(out var scopeNoise, out cutOut))
            {
                damage = scopeNoise / ScopeDamage.MaxExtraNoise;
            }

            var change = dark || addNoise > 0f || damage > 0f;
            if (!change)
            {
                if (!Changed.Remove(renderer.Pointer)) return;
                _restoring = true;
                try { renderer.SetMaterialProperties(); } // the game's own values
                finally { _restoring = false; }
                FirstRun.Log($"thermal {view}: normal again.");
                return;
            }

            Changed.Add(renderer.Pointer);
            if (dark)
            {
                material.SetTexture(StackThermal.RampTexId, Black);
                material.SetFloat(StackThermal.NoiseIntensityId, 0f);
            }
            else
            {
                // Damage is relative to the device's own values: the FLIR's noise is 2.37, a small added value is invisible.
                var ramp = renderer._runtimeSettings?.RampTexture;
                if (ramp != null) material.SetTexture(StackThermal.RampTexId, ramp);
                material.SetFloat(StackThermal.NoiseIntensityId, state.NoiseIntensity * (cutOut ? 4f : 1f + 2f * damage) + addNoise);
                if (state.ValuesCoefs != null)
                    material.SetFloat(StackThermal.MainTexColorCoefId, state.ValuesCoefs.MainTexColorCoef * (cutOut ? 0.2f : 1f - 0.3f * damage));
            }
            FirstRun.Log($"thermal {view}: {(dark ? "black, no power" : "low battery or damage")}.");
        }
        catch (Exception e)
        {
            FirstRun.Log($"thermal change failed: {e.Message}");
        }
    }
}

/// <summary>Right after the game writes the thermal material.</summary>
public class StackThermalMaterialPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(StackThermal), nameof(StackThermal.SetMaterialProperties));

    [PatchPostfix]
    public static void Postfix(StackThermal __instance) => StackThermalVision.Apply(__instance);
}

/// <summary>Every frame: a battery can die, or get a new cell, while the game does not write the material.</summary>
public class StackThermalRenderPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(StackThermal), nameof(StackThermal.Render));

    [PatchPrefix]
    public static void Prefix(StackThermal __instance) => StackThermalVision.Apply(__instance);
}
