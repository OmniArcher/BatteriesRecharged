using System.Text.Json;
using System.Text.Json.Serialization;

namespace BatteriesRecharged.Server;

/// <summary>One powered device as the registry sees it, after every source is merged.</summary>
public record DeviceSpec(string[] Batteries, int Cells, string? Category, double? Hours, bool Wireless, string Source, bool? Etched = null);

/// <summary>One category of devices (found by the item's game category) and what its devices take by default.</summary>
public record CategorySpec(string Name, string[] Batteries, int Cells, bool IsRedDot, bool Wireless);

/// <summary>The shape of devices.json, and of the drop-in file other mods ship (batteriesrecharged.json).</summary>
public class DeviceFile
{
    [JsonPropertyName("categories")] public Dictionary<string, FileCategory>? Categories { get; set; }
    [JsonPropertyName("devices")] public Dictionary<string, FileDevice>? Devices { get; set; }
    [JsonPropertyName("excluded")] public List<string>? Excluded { get; set; }
    /// <summary>Any other top-level key: a 24-character item ID is a device ("<id>": { "cells": 2, "cellType": [...] }).</summary>
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
}

public class FileCategory
{
    /// <summary>Battery sizes ("AA", "AAA", "CR123A", "CR2032", "CR1632", "CR1225", "1/3N", "18650", "D") or item IDs.</summary>
    [JsonPropertyName("batteries")] public List<string>? Batteries { get; set; }
    /// <summary>The same as "batteries" (the newer name). It wins if both are given.</summary>
    [JsonPropertyName("cellType")] public List<string>? CellType { get; set; }
    [JsonPropertyName("cells")] public int? Cells { get; set; }
    [JsonPropertyName("redDot")] public bool? RedDot { get; set; }
    [JsonPropertyName("wireless")] public bool? Wireless { get; set; }
}

public class FileDevice
{
    [JsonPropertyName("batteries")] public List<string>? Batteries { get; set; }
    /// <summary>The same as "batteries" (the newer name). It wins if both are given.</summary>
    [JsonPropertyName("cellType")] public List<string>? CellType { get; set; }
    [JsonPropertyName("cells")] public int? Cells { get; set; }
    /// <summary>Category name for the drain settings (config.json deviceRuntimeHours). Needed for devices outside our categories.</summary>
    [JsonPropertyName("category")] public string? Category { get; set; }
    /// <summary>Hours one full charge lasts while the device is on. Overrides the category's hours.</summary>
    [JsonPropertyName("hours")] public double? Hours { get; set; }
    [JsonPropertyName("wireless")] public bool? Wireless { get; set; }
    /// <summary>A sight whose reticle stays visible (unlit) with a dead or missing battery.</summary>
    [JsonPropertyName("etched")] public bool? Etched { get; set; }
}

/// <summary>
/// Which devices need batteries. Three sources, later ones win:
///   1. the built-in tables (BatteryDefinitions),
///   2. drop-in files from other mods: user/mods/*/batteriesrecharged.json,
///   3. this mod's own devices.json (the player's final say).
/// </summary>
public static class DeviceRegistry
{
    public const int MaxCells = 4;
    public const string DropInName = "batteriesrecharged.json";

    public static readonly Dictionary<string, string[]> Sizes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["AA"] = BatteryDefinitions.AA, ["AAA"] = BatteryDefinitions.AAA, ["CR123A"] = BatteryDefinitions.CR123A,
        ["CR2032"] = BatteryDefinitions.CR2032, ["CR1632"] = BatteryDefinitions.CR1632, ["CR1225"] = BatteryDefinitions.CR1225,
        ["1/3N"] = BatteryDefinitions.Lithium13N, ["18650"] = BatteryDefinitions.Li18650, ["D"] = BatteryDefinitions.D,
    };

    public static readonly Dictionary<string, CategorySpec> Categories = new();
    public static readonly Dictionary<string, DeviceSpec> Devices = new();
    public static readonly HashSet<string> Excluded = [];

    private static readonly JsonSerializerOptions Json = new() { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    private static readonly Dictionary<string, DeviceSpec> Registered = new();

    /// <summary>
    /// For other SERVER mods written in C#: say that an item needs batteries. Call it from your own IOnLoad that runs
    /// before ours (TypePriority below OnLoadOrder.SaveCallbacks - 100), after your item exists in the database.
    /// batteries: sizes "AA", "AAA", "CR123A", "CR2032", "CR1632", "CR1225", "1/3N", "18650", "D" (rechargeables of that size fit too) or item IDs.
    /// category: one of our categories ("NightVision", "Flashlight", "Headphones"...) or your own name; it picks the hours in
    /// config.json deviceRuntimeHours. hours: optional, hours one full charge lasts while on (replaces the category hours).
    /// Easier without code: ship a batteriesrecharged.json (see README).
    /// </summary>
    public static void Register(string itemId, string[] batteries, int cells = 1, string category = "Flashlight", double? hours = null, string source = "API")
    {
        var ids = new List<string>();
        foreach (var b in batteries)
        {
            if (Sizes.TryGetValue(b, out var family)) ids.AddRange(family);
            else if (b.Length == 24) ids.Add(b);
        }
        if (ids.Count == 0) return;
        Registered[itemId] = new DeviceSpec(ids.Distinct().ToArray(), ClampCells(cells), category, hours, false, source);
    }

    public static void Load(string modFolder, Action<string> info, Action<string> warn)
    {
        Categories.Clear(); Devices.Clear(); Excluded.Clear();

        // 1. Built-in tables.
        foreach (var c in BatteryDefinitions.Categories)
            Categories[c.CategoryName] = new CategorySpec(c.CategoryName, c.DefaultBatteries, 1, c.IsRedDot, false);
        foreach (var (id, batteries) in BatteryDefinitions.Overrides)
            Devices[id] = new DeviceSpec(batteries, 1, null, null, false, "built-in");
        foreach (var (id, radio) in BatteryDefinitions.Radios)
            Devices[id] = new DeviceSpec(radio.Batteries, 1, BatteryDefinitions.RadioCategory, radio.Hours, false, "built-in");
        foreach (var (id, w) in BatteryDefinitions.BuiltInWireless)
            Devices[id] = new DeviceSpec([ItemIds.SealedCell], 1, w.Category, w.Hours, true, "built-in");
        foreach (var id in BatteryDefinitions.Excluded) Excluded.Add(id);

        // 2. Drop-ins from other mods (sorted, so the result doesn't depend on the disk).
        var modsRoot = Directory.GetParent(modFolder.TrimEnd('/', '\\'))?.FullName;
        if (modsRoot != null && Directory.Exists(modsRoot))
            foreach (var dir in Directory.GetDirectories(modsRoot).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                var file = Path.Combine(dir, DropInName);
                if (!File.Exists(file) || Path.GetFullPath(dir) == Path.GetFullPath(modFolder)) continue;
                var name = Path.GetFileName(dir);
                if (Merge(file, name, warn)) info($"Device list from the mod '{name}' ({DropInName}) added.");
            }

        foreach (var (id, spec) in Registered) Devices[id] = spec; // from code (Register)

        // 3. Our own devices.json.
        var own = Path.Combine(modFolder, "devices.json");
        if (File.Exists(own)) Merge(own, "devices.json", warn);
        else warn("devices.json not found in the mod folder: using the built-in device tables only.");
    }

    private static bool Merge(string path, string source, Action<string> warn)
    {
        DeviceFile? file;
        try { file = JsonSerializer.Deserialize<DeviceFile>(File.ReadAllText(path), Json); }
        catch (Exception e) { warn($"Could not read {path} ({e.Message}). Skipped."); return false; }
        if (file is null) return false;

        foreach (var (name, c) in file.Categories ?? [])
        {
            Categories.TryGetValue(name, out var old);
            var batteries = ResolveBatteries(c.CellType ?? c.Batteries, warn, source) ?? old?.Batteries;
            if (batteries is null) { warn($"{source}: category '{name}' has no batteries. Skipped."); continue; }
            Categories[name] = new CategorySpec(name, batteries, ClampCells(c.Cells ?? old?.Cells ?? 1),
                c.RedDot ?? old?.IsRedDot ?? false, c.Wireless ?? old?.Wireless ?? false);
        }
        // Devices: the "devices" section (older layout) and top-level item IDs ("<id>": { "cells": 2, "cellType": [...] }).
        var devices = new Dictionary<string, FileDevice>(file.Devices ?? []);
        foreach (var (key, value) in file.Extra ?? [])
        {
            if (key.Length != 24) { warn($"{source}: unknown entry '{key}' ignored (an item ID has 24 characters)."); continue; }
            try { devices[key] = value.Deserialize<FileDevice>(Json) ?? new FileDevice(); }
            catch (Exception e) { warn($"{source}: could not read device {key} ({e.Message}). Skipped."); }
        }
        foreach (var (id, d) in devices)
        {
            Devices.TryGetValue(id, out var old);
            var batteries = ResolveBatteries(d.CellType ?? d.Batteries, warn, source) ?? old?.Batteries;
            if (batteries is null && d.Category != null && Categories.TryGetValue(d.Category, out var cat)) batteries = cat.Batteries;
            if (batteries is null) { warn($"{source}: device {id} has no batteries. Skipped."); continue; }
            Devices[id] = new DeviceSpec(batteries, ClampCells(d.Cells ?? old?.Cells ?? 1), d.Category ?? old?.Category,
                d.Hours ?? old?.Hours, d.Wireless ?? old?.Wireless ?? false, source, d.Etched ?? old?.Etched);
        }
        foreach (var id in file.Excluded ?? []) Excluded.Add(id);
        return true;
    }

    private static int ClampCells(int cells) => Math.Clamp(cells, 1, MaxCells);

    /// <summary>"AA" becomes the AA family; a 24-character item ID is taken as is. Null if the list is missing or empty.</summary>
    private static string[]? ResolveBatteries(List<string>? names, Action<string> warn, string source)
    {
        if (names is null || names.Count == 0) return null;
        var ids = new List<string>();
        foreach (var n in names)
        {
            if (Sizes.TryGetValue(n, out var family)) ids.AddRange(family);
            else if (n.Length == 24) ids.Add(n);
            else warn($"{source}: unknown battery '{n}' (use AA, AAA, CR123A, CR2032, CR1632, CR1225, 1/3N, 18650, D or an item ID).");
        }
        return ids.Count == 0 ? null : ids.Distinct().ToArray();
    }
}
