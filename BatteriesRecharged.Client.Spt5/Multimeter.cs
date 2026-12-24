using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using BatteriesRecharged.Client.Patches;
using Comfort.Common;
using EFT;
using EFT.Communications;
using EFT.InventoryLogic;
using EFT.UI;
using System.Text.Json;
using System.Text.Json.Serialization;
using SPTushonka.Common.Http;
using UnityEngine;

namespace BatteriesRecharged.Client;

/// <summary>
/// The portable multimeter (server item). It has its own charge, like a battery, and charges in the Charging Station.
/// Right-click a loose battery → MEASURE (see MeasurePatch) while a multimeter is on you (or in your stash, out of raid):
/// a message shows the battery's voltage and charge, and your character remembers it (BatteryMemory).
/// Each reading uses a little of the multimeter's charge and gives Intellect skill points.
///  - In raid: only our copy changes; the raid end saves it.
///  - Out of raid: the server changes the profile (route /batteriesrecharged/multimeter/use); we change our copy too.
/// </summary>
public static class Multimeter
{
    public const string Id = "95e1091b5ffbbe144822c732";
    private const float Cooldown = 1f;
    private static float _readyAt;

    public static bool Is(Item item) => item != null && item.TemplateId.ToString() == Id;

    /// <summary>The player's inventory controller, in raid and out of raid.</summary>
    public static InventoryController Controller =>
        Singleton<GameWorld>.Instance?.MainPlayer?.InventoryController ??
        (ItemUiContext.Instance != null ? UiController(ItemUiContext.Instance) : null);

    /// <summary>The inventory of the menu (stash and gear), or null.</summary>
    internal static InventoryController MenuController => ItemUiContext.Instance != null ? UiController(ItemUiContext.Instance) : null;

    private static InventoryController UiController(ItemUiContext x) => x._inventoryController;

    private static bool InRaid => Singleton<GameWorld>.Instance?.MainPlayer != null && !(Singleton<GameWorld>.Instance is HideoutGameWorld);

    /// <summary>The player's profile (for the Intellect skill and the memory file).</summary>
    public static Profile Profile =>
        Singleton<GameWorld>.Instance?.MainPlayer?.Profile ?? Controller?.Profile as Profile;

    /// <summary>
    /// The fullest multimeter on you (and in the stash out of raid). Null if there is none.
    /// Several inventories are searched: the one that holds the battery, the menu's, and the player's. In the hideout the
    /// player has its own copy of the inventory without the stash, so the player's alone is not enough.
    /// </summary>
    private static Item Find(Item battery)
    {
        var controllers = new[]
        {
            battery?.Owner as InventoryController,
            ItemUiContext.Instance != null ? UiController(ItemUiContext.Instance) : null,
            Singleton<GameWorld>.Instance?.MainPlayer?.InventoryController,
        };
        var items = Enumerable.Empty<Item>();
        foreach (var inventory in controllers.Where(c => c?.Inventory != null).Select(c => c.Inventory).Distinct())
        {
            items = items.Concat(inventory.Equipment.GetAllItems());
            if (!InRaid && inventory.Stash != null) items = items.Concat(inventory.Stash.GetAllItems());
        }
        return items.Where(Is).Distinct().OrderByDescending(m => m.GetItemComponent<ResourceComponent>()?.Value ?? 0f).FirstOrDefault();
    }

    public static void Measure(Item battery)
    {
        try
        {
            if (Time.unscaledTime < _readyAt) return;
            _readyAt = Time.unscaledTime + Cooldown;

            var settings = ServerSettings.Get();
            var cost = settings?.MultimeterUsePercent ?? 2f;
            var meter = Find(battery);
            var meterCharge = meter?.GetItemComponent<ResourceComponent>();
            if (meterCharge == null)
            {
                NotificationManager.DisplayWarningNotification("You need a multimeter on you");
                return;
            }
            if (meterCharge.Value < cost)
            {
                NotificationManager.DisplayWarningNotification("Multimeter: NO POWER");
                return;
            }

            var charge = battery.GetItemComponent<ResourceComponent>();
            if (charge == null || charge.MaxResource <= 0f) return;
            var percent = charge.Value / charge.MaxResource * 100f;

            // Use the multimeter's charge.
            meterCharge.Value = Mathf.Max(0f, meterCharge.Value - cost);
            meter.RaiseRefreshEvent();
            var xp = settings?.MultimeterIntellectXp ?? 0f;
            if (InRaid) AddIntellectXp(xp);
            else Report(meter.Id.ToString(), xp);

            BatteryMemory.Remember(battery, percent);
            battery.RaiseRefreshEvent();

            var volts = Voltage(battery, percent);
            NotificationManager.DisplayMessageNotification(
                $"{battery.ShortName.Localized()}: <color={Colour(percent)}>{volts:0.00} V ({Mathf.FloorToInt(percent + 0.001f)}%)</color>");
            Plugin.Verbose($"Multimeter: {battery.LocalizedName()} {volts:0.00} V, {percent:0.#}%; multimeter now {meterCharge.Value:0.#}.");
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"Multimeter failed: {e}");
        }
    }

    /// <summary>Out of raid: the server saves the multimeter's charge and the Intellect points.</summary>
    private static void Report(string meterId, float xp)
    {
        AddIntellectXp(xp); // our copy of the profile, so the skill screen shows it now
        var json = $"{{\"meterId\":\"{meterId}\"}}";
        Task.Run(async () =>
        {
            try
            {
                var reply = await RequestHandler.PostJsonAsync("/batteriesrecharged/multimeter/use", json);
                if (reply != "OK" && reply != "\"OK\"") Plugin.Log.LogWarning($"Multimeter: the server says {reply}");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Multimeter: couldn't reach the server: {e.Message}");
            }
        });
    }

    private static void AddIntellectXp(float xp)
    {
        if (xp <= 0f) return;
        try
        {
            var memory = Profile?.Skills?.Intellect;
            memory?.SetCurrent(memory.Current + xp);
        }
        catch (Exception e)
        {
            Plugin.Log.LogWarning($"Multimeter: couldn't add Intellect points: {e.Message}");
        }
    }

    // ---------------------------------------------------------------- voltage, the one place for battery chemistry

    private static readonly Dictionary<string, (float Full, float Empty)> Curves = new()
    {
        ["5672cb124bdc2d1a0f8b4568"] = (1.6f, 1.0f), // AA alkaline
        ["5672cb304bdc2dc2088b456a"] = (1.6f, 1.0f), // D alkaline
        ["11b5e7e0198a55a24fce9c0b"] = (1.6f, 1.0f), // AAA alkaline
        ["5095364572822821c3033f4c"] = (1.4f, 1.0f), // NiMH AA
        ["9977d5ed2db0e2369915f8b7"] = (1.4f, 1.0f), // NiMH AAA
        ["c6a9333ec824665bb8fea284"] = (3.0f, 2.0f), // CR123A lithium
        ["2ce3df847bd3dfb42dcb699a"] = (3.0f, 2.0f), // CR2032 lithium
        ["ef1e263266dfadabc26f4001"] = (3.0f, 2.0f), // CR1632 lithium
        ["311bbb8f5e4d020ce0de1118"] = (3.0f, 2.0f), // CR1225 lithium
        ["dedee526d8b686b660b74639"] = (3.0f, 2.0f), // 1/3N lithium
        ["9fecfae334987a86add19da4"] = (4.2f, 3.0f), // RCR123A li-ion
        ["446f69514b50fb543d2cfbaf"] = (4.2f, 3.0f), // 18650 li-ion
    };

    /// <summary>The voltage a battery shows at this charge (0-100). An empty battery reads a little below its "empty" voltage.</summary>
    public static float Voltage(Item battery, float percent)
    {
        var (full, empty) = Curves.TryGetValue(battery.TemplateId.ToString(), out var c) ? c : (1.6f, 1.0f);
        return percent <= 0.001f ? empty * 0.6f : Mathf.Lerp(empty, full, percent / 100f);
    }

    /// <summary>Green above 60%, yellow 25-60%, red above 0%, grey when empty.</summary>
    public static string Colour(float percent) =>
        percent > 60f ? "#5fd35f" : percent >= 25f ? "#e8d44d" : percent > 0.001f ? "#ff4433" : "#6b6b6b";
}

/// <summary>
/// What your character remembers about measured batteries (only matters with "Realistic battery charge" on).
/// A battery is remembered until its charge falls more than a margin below the reading, or until it is charged, or until
/// too many others are remembered (the oldest goes). The Intellect skill makes the margin and the list larger:
/// 5% and 5 batteries at level 0, 20% and 15 batteries at elite (51). Saved per profile in BepInEx\config.
/// </summary>
public static class BatteryMemory
{
    private const float EliteLevel = 51f;

    private class Entry
    {
        [JsonPropertyName("p")] public float Percent;
        [JsonPropertyName("t")] public long Time;
    }

    private static Dictionary<string, Entry> _entries;
    private static string _profileId;

    private static float Skill => Mathf.Clamp01((Multimeter.Profile?.Skills?.Intellect?.Level ?? 0) / EliteLevel);
    public static float Margin => 5f + 15f * Skill;
    public static int Capacity => 5 + Mathf.RoundToInt(10f * Skill);

    public static void Remember(Item battery, float percent)
    {
        var entries = Load();
        if (entries == null) return;
        entries[battery.Id.ToString()] = new Entry { Percent = percent, Time = DateTime.UtcNow.Ticks };
        foreach (var old in entries.OrderByDescending(e => e.Value.Time).Skip(Capacity).Select(e => e.Key).ToList())
            entries.Remove(old);
        Save();
    }

    /// <summary>The remembered reading (0-100), or null. Forgets it when the battery has changed too much.</summary>
    public static float? Recall(Item battery)
    {
        var entries = Load();
        if (entries == null || battery == null || !entries.TryGetValue(battery.Id.ToString(), out var entry)) return null;
        var charge = battery.GetItemComponent<ResourceComponent>();
        if (charge == null || charge.MaxResource <= 0f) return null;
        var now = charge.Value / charge.MaxResource * 100f;
        if (now < entry.Percent - Margin || now > entry.Percent + 1f) // drained too far, or charged
        {
            entries.Remove(battery.Id.ToString());
            Save();
            return null;
        }
        return entry.Percent;
    }

    private static string FilePath => Path.Combine(BepInEx.Paths.ConfigPath, "BatteriesRecharged.memory", $"{_profileId}.json");

    private static Dictionary<string, Entry> Load()
    {
        var id = Multimeter.Profile?.ProfileId;
        if (string.IsNullOrEmpty(id)) return null;
        if (id == _profileId && _entries != null) return _entries;
        _profileId = id;
        _entries = new Dictionary<string, Entry>();
        try
        {
            if (File.Exists(FilePath))
                _entries = JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(FilePath), Json.Options) ?? _entries;
        }
        catch (Exception e)
        {
            Plugin.Log.LogWarning($"Battery memory: couldn't read {FilePath}: {e.Message}");
        }
        return _entries;
    }

    private static void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(_entries, Json.Options));
        }
        catch (Exception e)
        {
            Plugin.Log.LogWarning($"Battery memory: couldn't save: {e.Message}");
        }
    }
}
