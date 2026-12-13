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

        // Add a battery slot to every powered device.
        var perCategory = new Dictionary<string, int>();
        var slottedDevices = new Dictionary<string, string[]>(); // device ID → batteries that fit
        var modded = new List<string>();
        foreach (var (id, item) in templates.Items.ToList())
        {
            if (item.Type != "Item") continue; // skip category folders ("Node")
            var category = FindDeviceCategory(item);
            if (category is null) continue;
            if (category.IsRedDot && !config.EnableRedDots) continue;
            if (BatteryDefinitions.Excluded.Contains(id)) continue;

            var batteries = BatteryDefinitions.Overrides.TryGetValue(id, out var o) ? o : category.DefaultBatteries;
            if (AddBatterySlot(id, batteries))
            {
                perCategory[category.CategoryName] = perCategory.GetValueOrDefault(category.CategoryName) + 1;
                slottedDevices[id] = batteries;
                ClientConfigRouter.DeviceCategories[id] = category.CategoryName; // sent to the client plugin for drain
                if (fromMods.Contains(id.ToString())) modded.Add($"{item.Name} ({id}) {category.CategoryName}");
            }
        }

        // S&M PRT's radios (only present when that mod is installed). Their battery can be changed in raid.
        foreach (var (id, radio) in BatteryDefinitions.Radios)
        {
            if (!templates.Items.TryGetValue(id, out var item) || item.Properties is null) continue;
            if (!AddBatterySlot(id, radio.Batteries)) continue;
            // PRT bases its radios on a compass or a chain, which hold no slots in game. Move them to "functional mod",
            // a class with slots (PRT itself does this for the battery mod it knows).
            item.Parent = ItemIds.FunctionalModCategory;
            item.Properties.RaidModdable = true;
            item.Properties.CanPutIntoDuringTheRaid = true;
            perCategory[BatteryDefinitions.RadioCategory] = perCategory.GetValueOrDefault(BatteryDefinitions.RadioCategory) + 1;
            slottedDevices[id] = radio.Batteries;
            ClientConfigRouter.DeviceCategories[id] = BatteryDefinitions.RadioCategory;
            modded.Add($"{item.Name} ({id}) {BatteryDefinitions.RadioCategory}");
        }

        // The slot's label in the modding screen. The game looks up slot names as upper-case text keys (e.g. "MOD_BARREL").
        foreach (var locale in localeTable.Global.Values)
            locale.AddTransformer(data =>
            {
                if (data is null) return data!;
                data["MOD_BATTERY"] = "BATTERY";
                data[BatteriesRechargedMod.BatterySlotName] = "BATTERY";
                return data;
            });

        var summary = string.Join(", ", perCategory.Select(kv => $"{kv.Key} {kv.Value}"));
        var total = perCategory.Values.Sum();
        logger.Success($"{Tag} Server side loaded: {BatteryDefinitions.NewBatteries.Length} batteries added.");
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
    private BatteryDefinitions.DeviceCategory? FindDeviceCategory(TemplateItem item)
    {
        var current = item;
        for (var depth = 0; depth < 20; depth++) // depth limit guards against a broken tree from a bad mod
        {
            if (!templates.Items.TryGetValue(current.Parent, out var parent)) return null;
            var match = BatteryDefinitions.Categories.FirstOrDefault(c => c.CategoryName == parent.Name);
            if (match is not null) return match;
            current = parent;
        }
        return null;
    }

    /// <summary>
    /// Adds an optional "mod_battery" slot to a device. The slot only accepts the listed batteries.
    /// Returns true if the slot was added.
    /// </summary>
    private bool AddBatterySlot(string deviceId, string[] allowedBatteries)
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

        slots.Add(new Slot
        {
            Name = BatteriesRechargedMod.BatterySlotName,
            Id = LootAndTraders.StableId(deviceId + BatteriesRechargedMod.BatterySlotName),
            Parent = deviceId,
            Properties = new SlotProperties
            {
                Filters =
                [
                    new SlotFilter
                    {
                        Shift = 0,
                        Filter = allowedBatteries.Select(id => new MongoId(id)).ToHashSet(),
                    },
                ],
            },
            Required = false,          // the device can exist without a battery (it just won't turn on)
            MergeSlotWithChildren = false,
            Prototype = SlotPrototype,
        });
        device.Properties.Slots = slots;

        return true;
    }
}
