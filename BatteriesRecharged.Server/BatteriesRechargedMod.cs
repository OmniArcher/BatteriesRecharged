using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Helpers.Server;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Spt.Mod;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Services.Modding.Custom;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Utils;

namespace BatteriesRecharged.Server;

/// <summary>
/// The mod's entry point.
/// [Injectable] tells SPT to create this class automatically, and
/// TypePriority = Preload + 1 makes it run right after the item database is imported
/// but BEFORE player profiles load. SPT requires new items to exist before profiles load.
/// SPT hands us the services we ask for in the constructor (this is "dependency injection").
/// </summary>
[Injectable(TypePriority = OnLoadOrder.Preload + 1)]
public class BatteriesRechargedMod(
    ISptLogger<BatteriesRechargedMod> logger,
    ModHelper modHelper,
    CustomItemService customItemService,
    TemplateTable templates,
    TradersTable traders,
    LocationTable locations,
    SPTarkov.Server.Core.Helpers.Bot.BotGeneratorHelper botGeneratorHelper,
    BotTable bots,
    ProfileHelper profileHelper,
    TimeUtil timeUtil,
    HideoutTable hideoutTable,
    LocaleTable localeTable,
    SPTarkov.Server.Core.Routers.EventOutputHolder eventOutputHolder) : IOnLoad
{
    private const string Tag = "[BatteriesRecharged]";
    public const string BatterySlotName = "mod_battery";
    private const string SlotPrototype = "55d30c4c4bdc2db4468b457e"; // the standard "slot" prototype every vanilla slot uses

    private ModConfig _config = new();

    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        _config = LoadConfig();
        logger.Info($"{Tag} Config loaded: enableRedDots={_config.EnableRedDots}, drainMultiplier={_config.DrainMultiplier}");

        // 1. Create the new battery items.
        foreach (var battery in BatteryDefinitions.NewBatteries)
            CreateBattery(battery);

        // 2. Give the vanilla AA and D batteries a 0-100 charge, like our new ones.
        foreach (var id in BatteryDefinitions.VanillaBatteries)
            MakeChargeable(id);

        // 2b. Create the battery packs, and turn on the patch that fills packs spawned in loot containers.
        foreach (var pack in BatteryDefinitions.Packs)
            CreatePack(pack);
        new StaticLootPackPatch().Enable();
        LootPackCheckPatch.Log = msg => logger.Info($"{Tag} {msg}");
        new LootPackCheckPatch().Enable(); // map loot: no pack reaches a raid short of batteries
        new MailPackPatch().Enable(); // packs sent by mail ("spt give", rewards) get their batteries
        if (LotsOfLootPackPatch.Target != null)
        {
            new LotsOfLootPackPatch().Enable();
            logger.Info($"{Tag} Lots of Loot found: its loot generator now fills battery packs fully.");
        }

        ClientConfigRouter.Config = _config;

        // 2c. Charging: the patch that charges batteries in the Charging Station's bays while the generator runs.
        BatteryCharger.Config = _config;
        BatteryCharger.Profiles = profileHelper;
        BatteryCharger.Time = timeUtil;
        BatteryCharger.Log = msg => logger.Info($"{Tag} {msg}");
        new ChargerHideoutUpdatePatch().Enable();

        // 2d. The Charging Station hideout area, and the patches that add it to profiles and let you take batteries out.
        ChargingStationArea.AddToDatabase(hideoutTable, localeTable, msg => logger.Info($"{Tag} {msg}"));
        ChargingStationProfilePatch.Log = msg => logger.Info($"{Tag} {msg}");
        new ChargingStationProfilePatch().Enable();
        ChargingStationTakeOutPatch.Output = eventOutputHolder;
        new ChargingStationTakeOutPatch().Enable();

        // 3. Add a battery slot to every powered device.
        var perCategory = new Dictionary<string, int>();
        var slottedDevices = new Dictionary<string, string[]>(); // device ID → batteries that fit
        foreach (var (id, item) in templates.Items.ToList())
        {
            if (item.Type != "Item") continue; // skip category folders ("Node")
            var category = FindDeviceCategory(item);
            if (category is null) continue;
            if (category.IsRedDot && !_config.EnableRedDots) continue;
            if (BatteryDefinitions.Excluded.Contains(id)) continue;

            var batteries = BatteryDefinitions.Overrides.TryGetValue(id, out var o) ? o : category.DefaultBatteries;
            if (AddBatterySlot(id, batteries))
            {
                perCategory[category.CategoryName] = perCategory.GetValueOrDefault(category.CategoryName) + 1;
                slottedDevices[id] = batteries;
                ClientConfigRouter.DeviceCategories[id] = category.CategoryName; // sent to the client plugin for drain
            }
        }

        // The slot's label in the modding screen. The game looks up slot names as upper-case text keys (e.g. "MOD_BARREL").
        foreach (var locale in localeTable.Global.Values)
            locale.AddTransformer(data =>
            {
                if (data is null) return data!;
                data["MOD_BATTERY"] = "BATTERY";
                data[BatterySlotName] = "BATTERY";
                return data;
            });

        var summary = string.Join(", ", perCategory.Select(kv => $"{kv.Key} {kv.Value}"));
        logger.Success($"{Tag} Server side loaded: {BatteryDefinitions.NewBatteries.Length} batteries added, " +
                       $"{perCategory.Values.Sum()} devices given a battery slot ({summary}).");
        if (!_config.EnableRedDots) logger.Info($"{Tag} Red dots skipped (enableRedDots is false in config.json).");

        // 4. Bots: batteries in their devices, with a random charge.
        logger.Info($"{Tag} Bots: battery pools added for {BotBatteries.Apply(bots, slottedDevices, _config)} bot types " +
                    $"(device battery chance {_config.BotDeviceBatteryChance}%).");
        BotBatteryChargePatch.Config = _config;
        new BotBatteryChargePatch().Enable();
        if (_config.DebugLogging)
        {
            string TierName(string role) =>
                _config.BotBatteryTiers.FirstOrDefault(kv => kv.Value == BotBatteryChargePatch.TierFor(role)).Key ?? "?";
            var samples = new[] { "assault", "pmcUSEC", "pmcBot", "exUsec", "followerBully", "sectantPriest", "sectantWarrior", "bossKilla", "infectedPmc", "gifter" };
            logger.Info($"{Tag} Bot battery tiers: {string.Join(", ", samples.Select(r => $"{r}={TierName(r)}"))}");
        }

        // 5. Traders and loot.
        var loot = new LootAndTraders(traders, locations, _config, msg => logger.Info($"{Tag} {msg}"));
        if (_config.AddTraderOffers)
        {
            logger.Info($"{Tag} Added {loot.AddTraderOffers()} trader offers.");
            if (Environment.GetEnvironmentVariable("BATTERIES_SELFTEST") == "1")
            {
                // Developer check: print every Mechanic offer for our items, with its contents and payment.
                var assort = traders["5a7c2eca46aef81a7ca2145d"].Assort!;
                var ours = BatteryDefinitions.NewBatteries.Select(b => b.Id).Concat(BatteryDefinitions.Packs.Select(p => p.Id)).ToHashSet();
                foreach (var root in assort.Items.Where(i => i.ParentId == "hideout" && ours.Contains(i.Template)))
                {
                    var children = assort.Items.Count(i => i.ParentId == root.Id.ToString());
                    var pay = assort.BarterScheme.TryGetValue(root.Id, out var scheme)
                        ? string.Join(" + ", scheme.SelectMany(s => s).Select(s => $"{s.Count}x{s.Template}"))
                        : "NO BARTER SCHEME";
                    logger.Info($"{Tag} SELFTEST offer {root.Id} tpl={root.Template} LL={assort.LoyalLevelItems.GetValueOrDefault(root.Id)} " +
                                $"stock={root.Upd?.StackObjectsCount} limit={root.Upd?.BuyRestrictionMax} children={children} pay={pay}");
                }
            }
        }
        if (_config.LootMultiplier > 0)
        {
            loot.AddContainerLoot();
            loot.AddFloorLoot();
            logger.Info($"{Tag} Registered container and floor loot (applied when each map loads). ");
            BotBatteryLootPatch.Config = _config;
            BotBatteryLootPatch.Helper = botGeneratorHelper;
            if (_config.DebugLogging) BotBatteryLootPatch.Log = msg => logger.Info($"{Tag} {msg}");
            new BotBatteryLootPatch().Enable();
            logger.Info($"{Tag} Bot spare batteries (scavs, PMCs, bosses): {_config.BotPocketBatteryChance}% in pockets/rig, " +
                        $"{_config.BotBackpackBatteryChance}% in the backpack.");

            // Developer self-test: load Customs' loot now, so the loot changes run (and log) at startup
            // instead of only when a raid loads. Only runs if the BATTERIES_SELFTEST environment variable is "1".
            if (Environment.GetEnvironmentVariable("BATTERIES_SELFTEST") == "1")
            {
                _ = locations.Bigmap.StaticLoot?.Value;
                _ = locations.Bigmap.LooseLoot?.Value;
            }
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

    /// <summary>Reads config.json from this mod's folder.</summary>
    private ModConfig LoadConfig()
    {
        var modFolder = modHelper.GetAbsolutePathToModFolder(Assembly.GetExecutingAssembly());
        try
        {
            return modHelper.GetJsonDataFromFile<ModConfig>(modFolder, "config.json") ?? new ModConfig();
        }
        catch (Exception ex)
        {
            logger.Warning($"{Tag} Could not read config.json ({ex.Message}). Using defaults.");
            return new ModConfig();
        }
    }

    /// <summary>
    /// Creates a new battery by copying an existing one and changing its name, price and charge capacity.
    /// </summary>
    private void CreateBattery(BatteryDefinition b)
    {
        var details = new NewItemFromCloneDetails
        {
            ItemTplToClone = b.CloneFrom,
            NewId = b.Id,
            ParentId = ItemIds.BatteryCategory,
            NewItemName = b.ShortName,
            OverrideProperties = new TemplateItemProperties
            {
                // Charge runs from 0 to 100, so it reads as a percentage.
                MaxResource = 100,
                Resource = 100,
            },
            HandbookParentId = ItemIds.HandbookElectronics,
            HandbookPriceRoubles = b.Price,
            FleaPriceRoubles = b.Price,
            AddToHandbook = true,
            AddToFleaPriceDb = true,
            Locales = new Dictionary<string, LocaleDetails>
            {
                ["en"] = new() { Name = b.Name, ShortName = b.ShortName, Description = b.Description },
            },
        };

        var result = customItemService.CreateItemFromClone(details, Assembly.GetExecutingAssembly());
        if (result.Success)
        {
            if (_config.DebugLogging) logger.Info($"{Tag} Created battery '{b.Name}' ({b.Id})");
        }
        else
        {
            logger.Error($"{Tag} Failed to create '{b.Name}': {string.Join("; ", result.Errors ?? [])}");
        }
    }

    /// <summary>
    /// Creates a battery pack: a copy of the Simple wallet (a small 1x1 container) whose inner grid
    /// is resized to fit exactly its batteries and only accepts that battery type.
    /// </summary>
    private void CreatePack(PackDefinition pack)
    {
        if (!templates.Items.TryGetValue(ItemIds.SimpleWallet, out var wallet))
        {
            logger.Error($"{Tag} Simple wallet not found, can't create '{pack.Name}'.");
            return;
        }

        var result = customItemService.CreateItemFromClone(new NewItemFromCloneDetails
        {
            ItemTplToClone = ItemIds.SimpleWallet,
            NewId = pack.Id,
            ParentId = wallet.Parent,
            NewItemName = pack.ShortName,
            OverrideProperties = new TemplateItemProperties
            {
                CanSellOnRagfair = false, // the flea market would list packs empty
            },
            HandbookParentId = ItemIds.HandbookElectronics,
            HandbookPriceRoubles = pack.Price,
            FleaPriceRoubles = pack.Price,
            AddToHandbook = true,
            AddToFleaPriceDb = true,
            Locales = new Dictionary<string, LocaleDetails>
            {
                ["en"] = new() { Name = pack.Name, ShortName = pack.ShortName, Description = pack.Description },
            },
        }, Assembly.GetExecutingAssembly());

        if (!result.Success)
        {
            logger.Error($"{Tag} Failed to create '{pack.Name}': {string.Join("; ", result.Errors ?? [])}");
            return;
        }

        // Replace the wallet's grid with one sized for this pack, accepting only its battery.
        var item = templates.Items[pack.Id];
        var walletGrid = wallet.Properties?.Grids?.FirstOrDefault();
        item.Properties!.Grids =
        [
            new Grid
            {
                Name = "main",
                Id = LootAndTraders.StableId(pack.Id + "grid"),
                Parent = pack.Id,
                Prototype = walletGrid?.Prototype,
                Properties = new GridProperties
                {
                    CellsH = pack.GridW,
                    CellsV = pack.GridH,
                    MinCount = 0,
                    MaxCount = 0,
                    MaxWeight = 0,
                    Filters = [new GridFilter { Filter = [new MongoId(pack.BatteryId)], ExcludedFilter = [] }],
                },
            },
        ];

        if (_config.DebugLogging) logger.Info($"{Tag} Created pack '{pack.Name}' ({pack.Id})");
    }

    /// <summary>Gives an existing (vanilla) battery a 0-100 charge.</summary>
    private void MakeChargeable(string itemId)
    {
        if (!templates.Items.TryGetValue(itemId, out var item) || item.Properties is null)
        {
            logger.Warning($"{Tag} Vanilla battery {itemId} not found, skipping.");
            return;
        }
        item.Properties.MaxResource = 100;
        item.Properties.Resource = 100;
        if (_config.DebugLogging) logger.Info($"{Tag} Made vanilla battery '{item.Name}' chargeable");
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
        if (slots.Any(s => s.Name == BatterySlotName))
        {
            logger.Warning($"{Tag} '{device.Name}' already has a battery slot, skipping.");
            return false;
        }

        slots.Add(new Slot
        {
            Name = BatterySlotName,
            Id = LootAndTraders.StableId(deviceId + BatterySlotName),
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
