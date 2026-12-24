using System.Collections.Generic;
using UnityEngine;

namespace BatteriesRecharged.Client;

/// <summary>How a sight's reticle is shown now.</summary>
internal enum ReticleState { Hidden, Lit, Unlit }

/// <summary>
/// The look of an etched reticle without its light. The game draws the reticle as one mesh with one glowing material
/// (shader "CW FX/Collimator": _Color is the colour, _HDR the glow). There is no separate light to switch off, so we
/// give the renderer a darker copy of its material, and give the original back when the power returns.
/// The game's scope mask reads CollimatorSight.Material, which we do not touch.
/// </summary>
internal static class UnlitReticle
{
    private static readonly int ColorId = Shader.PropertyToID("_Color");
    private static readonly int GlowId = Shader.PropertyToID("_HDR");

    private static readonly Dictionary<int, Material> UnlitOf = new Dictionary<int, Material>();    // original's ID -> dark copy
    private static readonly Dictionary<int, Material> OriginalOf = new Dictionary<int, Material>(); // dark copy's ID -> original

    public static void Set(Renderer renderer, bool unlit)
    {
        var current = renderer.sharedMaterial;
        if (current == null) return;
        var original = OriginalOf.TryGetValue(current.GetInstanceID(), out var known) ? known : current;
        if (!unlit)
        {
            if (known != null) renderer.sharedMaterial = original;
            return;
        }
        if (original == null) return; // unloaded by the game

        if (!UnlitOf.TryGetValue(original.GetInstanceID(), out var dark) || dark == null)
        {
            dark = new Material(original) { hideFlags = HideFlags.DontUnloadUnusedAsset };
            UnlitOf[original.GetInstanceID()] = dark;
            OriginalOf[dark.GetInstanceID()] = original;
        }
        var brightness = Plugin.UnlitReticleBrightness.Value;
        var colour = original.GetColor(ColorId);
        dark.SetColor(ColorId, new Color(colour.r * brightness, colour.g * brightness, colour.b * brightness, colour.a));
        if (original.HasProperty(GlowId)) dark.SetFloat(GlowId, Mathf.Lerp(1f, original.GetFloat(GlowId), brightness));
        renderer.sharedMaterial = dark;
    }
}
