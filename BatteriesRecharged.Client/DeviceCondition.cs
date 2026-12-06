using EFT.InventoryLogic;

namespace BatteriesRecharged.Client;

/// <summary>
/// The condition of a light, laser or powered sight: 1 = new, 0 = broken. It comes from the game's
/// <see cref="RepairableComponent"/>, which only Component Wear gives these devices (its Optics and
/// TacticalDevices categories). A device without one is always 1, so nothing changes without Component Wear.
/// Durability is taken against the template's maximum, not the current maximum: a repair lowers the maximum,
/// and a repaired device must still show its wear.
/// </summary>
internal static class DeviceCondition
{
    internal static float Condition(Item device)
    {
        var repairable = device?.GetItemComponent<RepairableComponent>();
        if (repairable == null) return 1f;
        var max = repairable.TemplateDurability > 0 ? repairable.TemplateDurability : repairable.MaxDurability;
        return max > 0f ? UnityEngine.Mathf.Clamp01(repairable.Durability / max) : 1f;
    }

    /// <summary>How bad the damage effects are: 0 at "Damage effects start below" and above, 1 at condition 0.</summary>
    internal static float Severity(Item device)
    {
        if (Plugin.DamagedDevices?.Value == false) return 0f;
        var start = Plugin.DamageStart?.Value ?? 0.5f;
        var condition = Condition(device);
        return condition >= start ? 0f : UnityEngine.Mathf.Clamp01(1f - condition / start);
    }

    /// <summary>True when the device is worn out completely: it counts as having no power.</summary>
    internal static bool IsBroken(Item device) =>
        Plugin.DamagedDevices?.Value != false && HasCondition(device) && Condition(device) <= 0.001f;

    /// <summary>
    /// The "loose contact" flicker of a damaged light: 1, or a short cut-out. Cut-outs come in bursts, more of
    /// them as the condition falls. Seeded like the battery flicker (but offset), so Fika screens match.
    /// </summary>
    internal static float Contact(Item device, int seed, float time)
    {
        var severity = Severity(device);
        if (severity <= 0f) return 1f;
        var offset = ((seed >> 10) & 1023) * 0.53f + 71.3f;
        var burst = UnityEngine.Mathf.PerlinNoise(time * 0.6f + offset, offset);
        if (burst > UnityEngine.Mathf.Lerp(0.35f, 0.75f, severity)) return 1f;
        var fast = UnityEngine.Mathf.PerlinNoise(time * 20f, offset);
        return fast < UnityEngine.Mathf.Lerp(0.25f, 0.5f, severity) ? 0.05f : 1f;
    }

    /// <summary>True when the device has a condition at all (Component Wear is on for its category).</summary>
    internal static bool HasCondition(Item device) => device?.GetItemComponent<RepairableComponent>() != null;
}
