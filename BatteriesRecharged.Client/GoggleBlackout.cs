using System;
using System.Reflection;
using BSG.CameraEffects;
using EFT.CameraControl;
using HarmonyLib;
using SPT.Reflection.Patching;
using UnityEngine;

namespace BatteriesRecharged.Client;

/// <summary>
/// Turns your view black while you wear switched-on NVGs or thermal goggles with no power (a dead screen).
///
/// How the game draws goggles: the main camera has a NightVision and a ThermalVision effect. Each one has a
/// material (a shader plus its settings) that turns the normal picture into the green NV / coloured thermal picture.
/// The first-person camera runs that material inside the game's upscaler (SSAA), not as a normal Unity image effect,
/// which is why our first attempt (an image effect that painted black) was skipped entirely.
///
/// So instead we change the goggles' own material while they're dead:
///  - night vision: its tint colour, brightness and noise go to 0, so every pixel comes out black
///    (that's the same trick the game uses for the short black flash when you switch NVGs on);
///  - thermal: its colour ramp (the palette that maps heat to colour) becomes plain black.
/// The game resets these settings itself (NV every frame, thermal before each frame), so once the battery has
/// power again everything goes back to normal on its own.
/// Only the main camera's effects are touched; scopes have their own cameras (see ScopePower).
/// </summary>
public static class GoggleBlackout
{
    /// <summary>True while worn, switched-on goggles have no power. Set every frame by the drain loop.</summary>
    public static bool Dark { get; private set; }

    public static void Set(bool dark)
    {
        if (dark == Dark) return;
        Dark = dark;
        if (dark) return;
        // Power is back: put the NV noise and brightness back straight away (the colour is reset every frame anyway).
        var camera = CameraManager.Instance?.Camera;
        var nightVision = camera != null ? camera.GetComponent<NightVision>() : null;
        if (nightVision != null) nightVision.ApplySettings();
    }

    internal static bool IsMainCamera(Component effect)
    {
        var camera = CameraManager.Instance?.Camera;
        return camera != null && effect.gameObject == camera.gameObject;
    }
}

/// <summary>
/// Dead NVGs: make the NV material output black.
/// Hooks OnPreCull (Unity calls it just before the camera draws), not Update: flipping the goggles makes the game
/// call NightVision.ApplySettings, which restores the normal green picture. If that runs after Update, a green
/// frame is drawn. OnPreCull comes after that.
/// </summary>
public class NightVisionBlackoutPatch : ModulePatch
{
    private static readonly int ColorId = Shader.PropertyToID("_Color");
    private static readonly int IntensityId = Shader.PropertyToID("_Intensity");
    private static readonly int NoiseIntensityId = Shader.PropertyToID("_NoiseIntensity");

    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(NightVision), nameof(NightVision.OnPreCull));

    [PatchPostfix]
    public static void Postfix(NightVision __instance)
    {
        if (!GoggleBlackout.Dark || !GoggleBlackout.IsMainCamera(__instance)) return;
        try
        {
            var material = __instance.Material;
            material.SetColor(ColorId, Color.black);
            material.SetFloat(IntensityId, 0f);
            material.SetFloat(NoiseIntensityId, 0f);
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"NV blackout failed: {e.Message}");
        }
    }
}

/// <summary>Dead thermal goggles: after the game sets the thermal material, swap its colour ramp for plain black.</summary>
public class ThermalBlackoutPatch : ModulePatch
{
    private static readonly int RampId = Shader.PropertyToID("_RampTex");
    private static readonly int NoiseIntensityId = Shader.PropertyToID("_NoiseIntensity");
    private static readonly AccessTools.FieldRef<ThermalVision, Material> MaterialRef =
        AccessTools.FieldRefAccess<ThermalVision, Material>("_material");

    private static Texture2D _black;
    /// <summary>A small, fully opaque black texture (Unity's built-in black one is transparent).</summary>
    private static Texture2D Black
    {
        get
        {
            if (_black != null) return _black;
            _black = new Texture2D(4, 4, TextureFormat.RGBA32, mipChain: false) { wrapMode = TextureWrapMode.Clamp };
            var pixels = new Color[16];
            for (var i = 0; i < pixels.Length; i++) pixels[i] = Color.black;
            _black.SetPixels(pixels);
            _black.Apply();
            return _black;
        }
    }

    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(ThermalVision), nameof(ThermalVision.SetMaterialProperties));

    [PatchPostfix]
    public static void Postfix(ThermalVision __instance)
    {
        if (!GoggleBlackout.Dark || !GoggleBlackout.IsMainCamera(__instance)) return;
        try
        {
            var material = MaterialRef(__instance);
            if (material == null) return;
            material.SetTexture(RampId, Black);
            material.SetFloat(NoiseIntensityId, 0f);
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"Thermal blackout failed: {e.Message}");
        }
    }
}
