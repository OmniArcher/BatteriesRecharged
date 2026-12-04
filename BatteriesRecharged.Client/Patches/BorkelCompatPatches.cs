using System;
using System.Reflection;
using HarmonyLib;
using SPT.Reflection.Patching;
using UnityEngine;

namespace BatteriesRecharged.Client.Patches;

/// <summary>
/// Compatibility with Borkel's Realistic NVGs (BorkelRNVG, plugin "com.borkel.nvgmasks").
///
/// For head-mounted NVGs that it knows, BorkelRNVG does not use the game's night vision picture at all: it clears the
/// game's NV drawing and draws its own with RealisticNightVisionRenderer. Our blackout, noise and darkening change
/// the GAME's NV material (GoggleBlackout, LowBatteryGoggles), so with BorkelRNVG they had no effect: a dead NVG
/// still showed a working picture. These two patches do the same things to BorkelRNVG's renderer:
///  - Dead or switched-off goggles (GoggleBlackout.Dark): the renderer draws plain black instead of its picture.
///  - Low battery: lower gain (darker, with the brownouts) and more noise, on top of BorkelRNVG's own values.
///
/// The renderer is found by its name, so this mod needs no reference to BorkelRNVG. Without BorkelRNVG, Available is
/// false and the patches are never enabled. NV scopes and thermal goggles still use the game's pipeline, so the
/// normal patches handle them.
/// </summary>
public static class BorkelCompat
{
    public const string Guid = "com.borkel.nvgmasks";

    /// <summary>BorkelRNVG's renderer type, or null when BorkelRNVG isn't installed.</summary>
    public static readonly Type Renderer = AccessTools.TypeByName("BorkelRNVG.Controllers.RealisticNightVisionRenderer");

    public static bool Available => Renderer != null;

    /// <summary>How much more noise at the F12 "Low battery noise" value: noise x (1 + NoiseFactor x that value).</summary>
    internal const float NoiseFactor = 4f;

    private static Texture2D _black;

    /// <summary>A 1x1 opaque black texture (Unity's built-in black one is transparent).</summary>
    internal static Texture2D Black
    {
        get
        {
            if (_black != null) return _black;
            _black = new Texture2D(1, 1, TextureFormat.RGBA32, false) { name = "BatteriesRecharged_black" };
            _black.SetPixel(0, 0, Color.black);
            _black.Apply();
            _black.hideFlags = HideFlags.DontUnloadUnusedAsset;
            return _black;
        }
    }

    internal static bool NightVisionOn(object renderer) =>
        Traverse.Create(renderer).Property("NightVisionEnabled").GetValue<bool>();
}

/// <summary>Dead or switched-off goggles: BorkelRNVG's renderer draws black (prefix on its RenderEffect).</summary>
public class BorkelBlackoutPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(BorkelCompat.Renderer, "RenderEffect");

    [PatchPrefix]
    public static bool Prefix(Component __instance, RenderTexture __1)
    {
        try
        {
            if (!GoggleBlackout.Dark || !GoggleBlackout.IsMainCamera(__instance) || !BorkelCompat.NightVisionOn(__instance))
                return true;
            Graphics.Blit(BorkelCompat.Black, __1); // __1 = destination
            return false; // skip BorkelRNVG's picture
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"BorkelRNVG blackout failed: {e.Message}");
            return true;
        }
    }
}

/// <summary>
/// Low battery: darker picture and more noise in BorkelRNVG's renderer. It sets all its shader values every frame in
/// SetFrameProperties, just before it draws; this postfix scales them right after.
/// </summary>
public class BorkelLowBatteryPatch : ModulePatch
{
    private static readonly int GainId = Shader.PropertyToID("_GlobalGainMultiplier");
    private static readonly int[] NoiseIds =
    {
        Shader.PropertyToID("_ReadNoise"), Shader.PropertyToID("_ShotNoise"),
        Shader.PropertyToID("_CoarseNoise"), Shader.PropertyToID("_Scintillation"),
    };

    private static AccessTools.FieldRef<object, Material> _material;

    protected override MethodBase GetTargetMethod()
    {
        _material = AccessTools.FieldRefAccess<Material>(BorkelCompat.Renderer, "material");
        return AccessTools.Method(BorkelCompat.Renderer, "SetFrameProperties");
    }

    [PatchPostfix]
    public static void Postfix(Component __instance)
    {
        var brightness = LowBatteryGoggles.Brightness;
        var extra = LowBatteryGoggles.ExtraNoise;
        if ((brightness >= 1f && extra <= 0f) || GoggleBlackout.Dark || !GoggleBlackout.IsMainCamera(__instance)) return;
        try
        {
            var material = _material(__instance);
            if (material == null) return;
            if (brightness < 1f) material.SetFloat(GainId, material.GetFloat(GainId) * brightness);
            if (extra > 0f)
            {
                var factor = 1f + BorkelCompat.NoiseFactor * extra;
                foreach (var id in NoiseIds) material.SetFloat(id, material.GetFloat(id) * factor);
            }
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"BorkelRNVG low battery effect failed: {e.Message}");
        }
    }
}
