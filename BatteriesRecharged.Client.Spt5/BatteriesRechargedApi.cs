using System;
using System.Collections.Generic;
using EFT.InventoryLogic;
using UnityEngine;

namespace BatteriesRecharged.Client;

/// <summary>
/// For other mods and compatibility patches (for example, for a mod that draws its own flashlight beams).
/// Keep these names and meanings stable. They can be used through a reference to this DLL, or through reflection.
/// </summary>
public static class BatteriesRechargedApi
{
    /// <summary>
    /// Goes up when something here changes in a way that other mods need to know about.
    /// 2: the flicker clock is SharedTime (UTC, the same on every computer) instead of Time.time; Seed() added.
    /// 3: GetBrightness(Item) includes the flicker of a damaged device (Component Wear).
    /// 4: ExtraActiveDevices and ExtraDevicePowerOff added (devices held outside the slots we scan, for example a flashlight in the other hand).
    /// 5: battery info for other mods: GetCellCount, GetCellPercents, GetBatterySizes, GetCategory, GetDrainPerHour, GetBatterySize, IsBattery.
    ///    Devices can have several cells: GetBatteryPercent is then the weakest cell (0 while a slot is empty).
    /// </summary>
    public const int Version = 5;

    /// <summary>Below this charge, devices show that their battery is low.</summary>
    public const float LowPercent = 15f;

    /// <summary>Below this charge, lights and lasers start to fade.</summary>
    public const float DimPercent = 30f;

    /// <summary>Below this charge, lights flicker.</summary>
    public const float CriticalPercent = 5f;

    /// <summary>
    /// Set this to true to dim and flicker the lights yourself (see GetBrightness). We then leave every light alone.
    /// </summary>
    public static bool LightsHandledByOtherMod;

    /// <summary>
    /// For a mod that holds a powered device outside the slots we scan (worn gear and weapons): a flashlight used from a
    /// pocket or vest, for example. Set this to a function that returns the devices that are in use for this player right
    /// now (return nothing when none). We drain their batteries like a worn flashlight (using the device's "Flashlight",
    /// "TacticalCombo" or "LightLaser" settings and its LightComponent.IsActive). Called about once a second, only for
    /// the local player. Keep it cheap and don't throw.
    /// Example (reflection): the field is static, of type Func&lt;EFT.Player, IEnumerable&lt;EFT.InventoryLogic.Item&gt;&gt;.
    /// </summary>
    public static Func<EFT.Player, IEnumerable<Item>> ExtraActiveDevices;

    /// <summary>
    /// Optional. When an ExtraActiveDevices device runs out of power, we call this to switch it off (you know how your
    /// mod switches its light). If it is null we switch the device's LightComponent off the way we do for a helmet light.
    /// </summary>
    public static Action<Item> ExtraDevicePowerOff;

    /// <summary>The battery's charge, 0-100. 0 if there's no battery in it, -1 if the item isn't a powered device.</summary>
    public static float GetBatteryPercent(Item device)
    {
        if (device == null || Power.BatterySlot(device) == null) return -1f;
        var charge = Power.BatteryCharge(device);
        return charge == null || charge.MaxResource <= 0f ? 0f : charge.Value / charge.MaxResource * 100f;
    }

    // ---- Battery information (v5) ----

    /// <summary>Battery size name by item ID: the same names devices.json uses.</summary>
    private static readonly Dictionary<string, string> SizeById = new Dictionary<string, string>
    {
        ["5672cb124bdc2d1a0f8b4568"] = "AA", ["5095364572822821c3033f4c"] = "AA",
        ["11b5e7e0198a55a24fce9c0b"] = "AAA", ["9977d5ed2db0e2369915f8b7"] = "AAA",
        ["c6a9333ec824665bb8fea284"] = "CR123A", ["9fecfae334987a86add19da4"] = "CR123A",
        ["2ce3df847bd3dfb42dcb699a"] = "CR2032",
        ["ef1e263266dfadabc26f4001"] = "CR1632", ["311bbb8f5e4d020ce0de1118"] = "CR1225", ["dedee526d8b686b660b74639"] = "1/3N",
        ["446f69514b50fb543d2cfbaf"] = "18650",
        ["5672cb304bdc2dc2088b456a"] = "D",
    };

    /// <summary>Is this item one of the batteries that power devices (AA, AAA, CR123A, CR2032, 18650, D, disposable or rechargeable)?</summary>
    public static bool IsBattery(Item item) => item != null && SizeById.ContainsKey(item.TemplateId.ToString());

    /// <summary>The size of a battery item: "AA", "AAA", "CR123A", "CR2032", "18650" or "D". Null if it isn't one of ours.</summary>
    public static string GetBatterySize(Item battery) =>
        battery != null && SizeById.TryGetValue(battery.TemplateId.ToString(), out var size) ? size : null;

    /// <summary>How many battery slots the device has. 0 if it isn't a powered device.</summary>
    public static int GetCellCount(Item device) => Power.CellCount(device);

    /// <summary>The charge (0-100) of each cell in slot order. An empty slot is 0.</summary>
    public static float[] GetCellPercents(Item device)
    {
        var slots = Power.CellSlots(device);
        var result = new float[slots.Count];
        for (var i = 0; i < slots.Count; i++)
        {
            var charge = slots[i].ContainedItem?.GetItemComponent<ResourceComponent>();
            result[i] = charge == null || charge.MaxResource <= 0f ? 0f : charge.Value / charge.MaxResource * 100f;
        }
        return result;
    }

    /// <summary>The battery sizes that fit the device ("AA", "CR123A"...). Empty if it isn't a powered device.</summary>
    public static string[] GetBatterySizes(Item device)
    {
        var slot = Power.BatterySlot(device);
        var sizes = new List<string>();
        if (slot == null) return sizes.ToArray();
        foreach (var filter in slot.Filters)
            foreach (var id in filter.Filter)
                if (SizeById.TryGetValue(id.ToString(), out var size) && !sizes.Contains(size)) sizes.Add(size);
        return sizes.ToArray();
    }

    /// <summary>The device's category as the mod sees it: "NightVision", "Flashlight", "Headphones"... Null if it isn't a powered device.</summary>
    public static string GetCategory(Item device) => Power.Category(device);

    /// <summary>How much charge (percent of a full battery) the device uses per hour while it is on, with the server's drain multiplier. -1 if unknown.</summary>
    public static float GetDrainPerHour(Item device)
    {
        var settings = ServerSettings.Get();
        if (device == null || settings == null || !settings.Devices.TryGetValue(device.TemplateId.ToString(), out var info)) return -1f;
        return 100f / Mathf.Max(0.01f, info.Hours) * settings.DrainMultiplier;
    }

    /// <summary>
    /// How bright this device's light or laser is right now: multiply the normal brightness by it. 1 = normal, 0 = dark.
    /// Ask every frame: it includes the flicker. Items that aren't powered devices are always 1.
    /// </summary>
    public static float GetBrightness(Item device)
    {
        var percent = GetBatteryPercent(device);
        if (percent < 0f) return 1f;
        var seed = Seed(device);
        var time = SharedTime;
        var battery = percent >= DimPercent ? 1f : GetBrightness(percent, seed, time);
        return Mathf.Min(battery, DeviceCondition.Contact(device, seed, time));
    }

    /// <summary>The flicker seed of a device: from its item id, so it's the same in every player's game.</summary>
    public static int Seed(Item device)
    {
        // Not string.GetHashCode: in .NET that number is different in every game process, and players must see the same flicker.
        var hash = 17;
        foreach (var c in device.Id.ToString()) hash = unchecked(hash * 31 + c);
        return hash;
    }

    /// <summary>
    /// The clock for the flicker, in seconds: the computer's UTC time of day (wraps every hour). Unlike Unity's
    /// Time.time it's about the same on every player's computer, so in Fika everybody sees the same flicker.
    /// </summary>
    public static float SharedTime => (float)(DateTime.UtcNow.TimeOfDay.TotalSeconds % 3600.0);

    /// <summary>
    /// The same, worked out from the charge alone. The seed keeps two devices from flickering together.
    /// Follows the player's F12 settings: 1 when "Light dimming and flicker" is off, and "Lowest light brightness" near 0%.
    /// </summary>
    public static float GetBrightness(float percent, int seed, float time) => Fade(percent, seed, time, DimPercent);

    /// <summary>The brightness curve: full at "start" percent and above, the lowest brightness near 0%.</summary>
    internal static float Fade(float percent, int seed, float time, float start)
    {
        if (percent >= start) return 1f;
        if (percent <= 0f) return 0f;
        if (Plugin.LightDimming?.Value == false) return 1f;
        var lowest = Plugin.LowestBrightness?.Value ?? 0.35f;
        var brightness = Mathf.Lerp(lowest, 1f, percent / start);
        if (percent < CriticalPercent)
        {
            var offset = (seed & 1023) * 0.37f;
            if (Mathf.PerlinNoise(time * 9f + offset, offset) < 0.38f) brightness *= 0.15f;
        }
        return brightness;
    }
}
