using System;
using System.Collections.Generic;
using EFT.InventoryLogic;
using HarmonyLib;
using ThatsLit;
using UnityEngine;

namespace BatteriesRecharged.Client;

/// <summary>
/// Bots' night vision goggles and night vision / thermal scopes, in That's Lit.
///
/// That's Lit gives a bot a bonus for its goggles or scope (it sees better in the dark, or through foliage) from a
/// template for that item, and never checks whether the device works. Its ThatsLitCompat.FindGoggle / FindScope give
/// the template. After them we change the answer, by how well the device works right now:
///  - no power (empty battery, or broken): no template at all, so no bonus
///  - worn (Component Wear condition below "Damage effects start below"): the bonus shrinks to zero at condition 0
///  - a brownout (the flicker of a damaged device): no bonus for that moment
/// A shrunk template is a copy with the darkness effect and the thermal distance scaled; copies are kept (by steps of 10%),
/// so a check costs a dictionary lookup, not new objects. A healthy device keeps That's Lit's own template.
/// </summary>
internal static class GearFactor
{
    private const float CacheSeconds = 0.25f;

    private static readonly object Lock = new object();
    private static readonly Dictionary<Item, (float at, float factor)> Factors = new Dictionary<Item, (float, float)>();
    private static readonly Dictionary<(object, int), object> Copies = new Dictionary<(object, int), object>();

    /// <summary>How well the device works: 1 = fully, 0 = not at all. Worked out at most every 0.25 s per item.</summary>
    public static float Of(Item item)
    {
        if (item == null) return 1f;
        var now = Time.time;
        lock (Lock)
        {
            if (Factors.TryGetValue(item, out var known) && now - known.at < CacheSeconds) return known.factor;
            var factor = Power.IsPowered(item)
                ? (1f - DeviceCondition.Severity(item)) * DeviceCondition.Contact(item, BatteriesRechargedApi.Seed(item), BatteriesRechargedApi.SharedTime)
                : 0f;
            if (Factors.Count > 64) Factors.Clear();
            Factors[item] = (now, factor);
            return factor;
        }
    }

    /// <summary>The factor in steps of 0.1 (0 to 10), so that copies of a template can be reused.</summary>
    public static int Step(float factor) => Mathf.Clamp(Mathf.RoundToInt(factor * 10f), 0, 10);

    public static T Copy<T>(T template, int step, Func<T, float, T> scale) where T : class
    {
        lock (Lock)
        {
            if (Copies.TryGetValue((template, step), out var found)) return (T)found;
            var copy = scale(template, step / 10f);
            Copies[(template, step)] = copy;
            return copy;
        }
    }

    public static ThatsLitCompat.NightVision Scale(ThatsLitCompat.NightVision night, float k) => night == null ? null : new ThatsLitCompat.NightVision
    {
        horizontalFOV = night.horizontalFOV,
        verticalFOV = night.verticalFOV,
        nullification = night.nullification * k,
        nullificationDarker = night.nullificationDarker * k,
        nullificationExtremeDark = night.nullificationExtremeDark * k,
    };

    public static ThatsLitCompat.Thermal Scale(ThatsLitCompat.Thermal thermal, float k) => thermal == null ? null : new ThatsLitCompat.Thermal
    {
        horizontalFOV = thermal.horizontalFOV,
        verticalFOV = thermal.verticalFOV,
        effectiveDistance = Mathf.RoundToInt(thermal.effectiveDistance * k),
    };
}

internal static class BotGearPatch
{
    public static void Goggle(NightVisionComponent goggle, ref ThatsLitCompat.GoggleTemplate __result)
    {
        try
        {
            if (__result == null || ThatsLitSupport.GearFailure?.Value != true) return;
            var step = GearFactor.Step(GearFactor.Of(goggle?.Item));
            if (step >= 10) return;
            __result = step <= 0 ? null : GearFactor.Copy(__result, step, (t, k) => new ThatsLitCompat.GoggleTemplate
            {
                name = t.name,
                nightVision = GearFactor.Scale(t.nightVision, k),
                thermal = GearFactor.Scale(t.thermal, k),
            });
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"That's Lit goggle bonus: {e.Message}");
        }
    }

    public static void Scope(SightComponent sight, ref ThatsLitCompat.ScopeTemplate __result)
    {
        try
        {
            if (__result == null || ThatsLitSupport.GearFailure?.Value != true) return;
            var step = GearFactor.Step(GearFactor.Of(sight?.Item));
            if (step >= 10) return;
            __result = step <= 0 ? null : GearFactor.Copy(__result, step, (t, k) => new ThatsLitCompat.ScopeTemplate
            {
                name = t.name,
                nightVision = GearFactor.Scale(t.nightVision, k),
                thermal = GearFactor.Scale(t.thermal, k),
            });
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"That's Lit scope bonus: {e.Message}");
        }
    }
}
