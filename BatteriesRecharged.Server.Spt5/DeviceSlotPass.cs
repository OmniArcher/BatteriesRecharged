using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Spt.Tables;
#if SPT40
using SPTarkov.Server.Core.Services;
using SPTarkov.Server.Core.Services.Mod;
#else
using SPTarkov.Server.Core.Services.Modding;
#endif

namespace BatteriesRecharged.Server;

/// <summary>
/// Gives every powered device a battery slot, and bots the batteries for those slots.
/// It runs later than <see cref="BatteriesRechargedMod"/>, so that devices from other item mods are in the database.
/// SaveCallbacks - 100 is the latest safe moment: SPT refuses new items once profiles load, and profiles must see the
/// slots when they load. The flea market and presets are built after this point.
/// </summary>
[Injectable(TypePriority = OnLoadOrder.SaveCallbacks - 100)]
#if SPT40
public class DeviceSlotPass(
    ISptLogger<DeviceSlotPass> logger,
    DatabaseService database,
    ModItemCacheService modItems) : IOnLoad
{
    private TemplateTable templates => database.GetTemplates();
    private LocaleTable localeTable => database.GetLocales();

    public Task OnLoad() => OnLoadAsync(CancellationToken.None);
#else
public class DeviceSlotPass(
    ISptLogger<DeviceSlotPass> logger,
    TemplateTable templates,
    LocaleTable localeTable,
    ModItemCacheService modItems) : IOnLoad
{
#endif
    private const string Tag = "[BatteriesRecharged]";
    private const string SlotPrototype = "55d30c4c4bdc2db4468b457e"; // the standard "slot" prototype every vanilla slot uses

    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        var config = BatteriesRechargedMod.LoadedConfig;
        var fromMods = modItems.GetAllCachedModItemIds().Values.SelectMany(ids => ids).Select(id => id.ToString()).ToHashSet();

        // Which devices need batteries: built-in tables, other mods' drop-in files and our devices.json (see DeviceRegistry).
        WirelessCells.Devices.Clear();
        DeviceRegistry.Load(BatteriesRechargedMod.ModFolder, msg => logger.Info($"{Tag} {msg}"), msg => logger.Warning($"{Tag} {msg}"));

        // Add the battery slots to every powered device.
        var perCategory = new Dictionary<string, int>();
        var slottedDevices = new Dictionary<string, string[]>(); // device ID → batteries that fit
        var modded = new List<string>();
        foreach (var (id, item) in templates.Items.ToList())
        {
            if (item.Type != "Item") continue; // skip category folders ("Node")
            if (DeviceRegistry.Excluded.Contains(id)) continue;
            DeviceRegistry.Devices.TryGetValue(id, out var listed);
            var category = FindDeviceCategory(item);
            if (listed is null && category is null) continue;
            if (listed is null && category!.IsRedDot && !config.EnableRedDots) continue;
            if (listed is not null && category is { IsRedDot: true } && !config.EnableRedDots) continue;

            var categoryName = listed?.Category ?? category?.Name;
            if (categoryName is null) { logger.Warning($"{Tag} Device {id} has no category (add \"category\" to its entry): skipped."); continue; }
            var batteries = listed?.Batteries ?? category!.Batteries;
            var cells = listed?.Cells ?? category!.Cells;
            var wireless = listed?.Wireless ?? category?.Wireless ?? false;
            if (wireless) { batteries = [ItemIds.SealedCell]; cells = 1; } // one sealed cell, locked in the device
            if (!AddBatterySlots(id, batteries, cells, locked: wireless)) continue;

            if (categoryName == BatteryDefinitions.RadioCategory && item.Properties is not null)
            {
                // PRT bases its radios on a compass or a chain, which hold no slots in game. Move them to "functional mod",
                // a class with slots (PRT itself does this for the battery mod it knows).
                item.Parent = ItemIds.FunctionalModCategory;
                item.Properties.RaidModdable = true;
                item.Properties.CanPutIntoDuringTheRaid = true;
            }
            perCategory[categoryName] = perCategory.GetValueOrDefault(categoryName) + 1;
            slottedDevices[id] = batteries;
            ClientConfigRouter.DeviceCategories[id] = categoryName; // sent to the client plugin for drain
            ClientConfigRouter.DeviceCells[id] = cells;
            if (listed?.Hours is { } hours) ClientConfigRouter.DeviceHours[id] = hours;
            if (listed?.Etched ?? BatteryDefinitions.Etched.Contains(id)) ClientConfigRouter.EtchedDevices.Add(id);
            if (wireless) { ClientConfigRouter.WirelessDevices.Add(id); WirelessCells.Devices.Add(id); }
            if (fromMods.Contains(id.ToString()) || categoryName == BatteryDefinitions.RadioCategory)
                modded.Add($"{item.Name} ({id}) {categoryName}");
        }

        // The slot's label in the modding screen. The game looks up slot names as upper-case text keys (e.g. "MOD_BARREL").
        foreach (var locale in localeTable.Global.Values)
            locale.AddTransformer(data =>
            {
                if (data is null) return data!;
                data["MOD_BATTERY"] = "BATTERY";
                data[BatteriesRechargedMod.BatterySlotName] = "BATTERY";
                for (var cell = 2; cell <= DeviceRegistry.MaxCells; cell++)
                {
                    data[BatteriesRechargedMod.CellSlotName(cell).ToUpperInvariant()] = $"BATTERY {cell}";
                    data[BatteriesRechargedMod.CellSlotName(cell)] = $"BATTERY {cell}";
                }
                return data;
            });

        var summary = string.Join(", ", perCategory.Select(kv => $"{kv.Key} {kv.Value}"));
        var total = perCategory.Values.Sum();
        logger.Success($"{Tag} Server side loaded: {BatteryDefinitions.NewBatteries.Length} batteries added.");
        logger.Info($"{Tag} Wireless devices (sealed cell): {WirelessCells.Devices.Count}.");
        logger.Info($"{Tag} Battery slots: {total - modded.Count} vanilla, {modded.Count} modded devices ({summary}).");
        if (config.DebugLogging)
            foreach (var line in modded) logger.Info($"{Tag} Modded device given a battery slot: {line}");
        if (!config.EnableRedDots) logger.Info($"{Tag} Red dots skipped (enableRedDots is false in config.json).");

        // Bots: batteries in their devices, with a random charge.
        BotDeviceFillPatch.Config = config;
        BotDeviceFillPatch.Devices = slottedDevices;
        if (config.DebugLogging) BotDeviceFillPatch.Log = msg => logger.Info($"{Tag} {msg}");
        new BotDeviceFillPatch().Enable();
        if (BotFinishedPatch.Target != null) new BotFinishedPatch().Enable();
        else logger.Warning($"{Tag} BotController.TryGenerateSingleBot not found: bots from loadout mods that skip SPT's inventory generator get no device batteries.");
        BotDeviceWear.Config = config;
        BotDeviceWear.Templates = templates.Items;
        if (config.DebugLogging) BotDeviceWear.Log = msg => logger.Info($"{Tag} {msg}");
        BotDeviceWear.Info = msg => logger.Info($"{Tag} {msg}"); // Component Wear loads after this pass: the first bot reports
        new BotBatteryOnlySlotPatch().Enable();
        if (ApbsBotBatteryOnlySlotPatch.Target != null)
        {
            new ApbsBotBatteryOnlySlotPatch().Enable();
            if (config.DebugLogging) logger.Info($"{Tag} Progressive Bot System: headsets are skipped in its mod generator.");
        }
        logger.Info($"{Tag} Bots: empty devices get a battery when a bot is generated " +
                    $"(device battery chance {config.BotDeviceBatteryChance}%).");
        BotBatteryChargePatch.Config = config;
        new BotBatteryChargePatch().Enable();
        if (config.DebugLogging)
        {
            string TierName(string role) =>
                config.BotBatteryTiers.FirstOrDefault(kv => kv.Value == BotBatteryChargePatch.TierFor(role)).Key ?? "?";
            var samples = new[] { "assault", "pmcUSEC", "pmcBot", "exUsec", "followerBully", "sectantPriest", "sectantWarrior", "bossKilla", "infectedPmc", "gifter" };
            logger.Info($"{Tag} Bot battery tiers: {string.Join(", ", samples.Select(r => $"{r}={TierName(r)}"))}");
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Walks up an item's category tree (e.g. PVS-14 → NightVision → SpecialItem → Item)
    /// and returns the first device category we handle, or null if it isn't a powered device.
    /// </summary>
    private CategorySpec? FindDeviceCategory(TemplateItem item)
    {
        var current = item;
        for (var depth = 0; depth < 20; depth++) // depth limit guards against a broken tree from a bad mod
        {
            if (!templates.Items.TryGetValue(current.Parent, out var parent)) return null;
            if (DeviceRegistry.Categories.TryGetValue(parent.Name ?? "", out var match)) return match;
            current = parent;
        }
        return null;
    }

    /// <summary>
    /// Adds the optional battery slots to a device: "mod_battery", then "mod_battery_2" and so on for devices with several cells. They only accept the listed batteries.
    /// Returns true if the slot was added.
    /// </summary>
    private bool AddBatterySlots(string deviceId, string[] allowedBatteries, int cells, bool locked = false)
    {
        if (!templates.Items.TryGetValue(deviceId, out var device) || device.Properties is null)
        {
            logger.Warning($"{Tag} Device {deviceId} not found in the item database, skipping.");
            return false;
        }

        var slots = device.Properties.Slots?.ToList() ?? [];
        if (slots.Any(s => s.Name == BatteriesRechargedMod.BatterySlotName))
        {
            logger.Warning($"{Tag} '{device.Name}' ({deviceId}) already has a battery slot (another battery mod?), skipping.");
            return false;
        }

        for (var cell = 1; cell <= cells; cell++)
        {
            var slotName = BatteriesRechargedMod.CellSlotName(cell);
            slots.Add(new Slot
            {
                Name = slotName,
                Id = LootAndTraders.StableId(deviceId + slotName),
                Parent = deviceId,
                Properties = new SlotProperties
                {
                    Filters =
                    [
                        new SlotFilter
                        {
                            Shift = 0,
                            Locked = locked ? true : null, // wireless devices: the sealed cell cannot be taken out or swapped
                            Filter = allowedBatteries.Select(id => new MongoId(id)).ToHashSet(),
                        },
                    ],
                },
                Required = false,          // the device can exist without a battery (it just won't turn on)
                MergeSlotWithChildren = false,
                Prototype = SlotPrototype,
            });
        }
        device.Properties.Slots = slots;

        return true;
    }
}

/// <summary>
/// Puts the batteries a device takes at the top of its description.
/// It runs last: item mods that write their descriptions later would replace the line.
/// </summary>
[Injectable(TypePriority = int.MaxValue)]
public class BatteryDescriptions(LocaleTable localeTable) : IOnLoad
{
    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        foreach (var locale in localeTable.Global.Values)
            locale.AddTransformer(data =>
            {
                if (data is null) return data!;
                foreach (var (id, batteries) in BotDeviceFillPatch.Devices)
                {
                    var names = string.Join(" / ", batteries.Select(b => data.GetValueOrDefault($"{b} ShortName")));
                    var cells = ClientConfigRouter.DeviceCells[id];
                    data[$"{id} Description"] = $"Battery: {(cells > 1 ? $"{cells}x " : "")}{names}\n\n{data.GetValueOrDefault($"{id} Description")}";
                }
                return data;
            });
        return Task.CompletedTask;
    }
}
