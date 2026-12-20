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
/// TypePriority = Preload + 2 (after other mods that add items at Preload + 1, such as FlashlightOffhand) makes it run right after the item database is imported
/// but BEFORE player profiles load. SPT requires new items to exist before profiles load.
/// SPT hands us the services we ask for in the constructor (this is "dependency injection").
/// </summary>
#if SPT40
// SPT 4.0: no Preload step (PostDBModLoader is the same moment), and the database tables come from DatabaseService.
[Injectable(TypePriority = OnLoadOrder.PostDBModLoader + 1)]
public class BatteriesRechargedMod(
    ISptLogger<BatteriesRechargedMod> logger,
    ModHelper modHelper,
    CustomItemService customItemService,
    DatabaseService database,
    BotGeneratorHelper botGeneratorHelper,
    ProfileHelper profileHelper,
    TimeUtil timeUtil,
    InventoryHelper inventoryHelper,
    SPTarkov.Server.Core.Routers.EventOutputHolder eventOutputHolder) : IOnLoad
{
    private TemplateTable templates => database.GetTemplates();
    private TradersTable traders => database.GetTraders();
    private LocationTable locations => database.GetLocations();
    private HideoutTable hideoutTable => database.GetHideout();
    private LocaleTable localeTable => database.GetLocales();

    public Task OnLoad() => OnLoadAsync(CancellationToken.None);
#else
[Injectable(TypePriority = OnLoadOrder.Preload + 2)]
public class BatteriesRechargedMod(
    ISptLogger<BatteriesRechargedMod> logger,
    ModHelper modHelper,
    CustomItemService customItemService,
    TemplateTable templates,
    TradersTable traders,
    LocationTable locations,
    SPTarkov.Server.Core.Helpers.Bot.BotGeneratorHelper botGeneratorHelper,
    ProfileHelper profileHelper,
    TimeUtil timeUtil,
    HideoutTable hideoutTable,
    LocaleTable localeTable,
    InventoryHelper inventoryHelper,
    SPTarkov.Server.Core.Routers.EventOutputHolder eventOutputHolder
#if SPT5
    , SPTarkov.Server.Core.Utils.Cloners.ICloner cloner
#endif
    ) : IOnLoad
{
#endif
    private const string Tag = "[BatteriesRecharged]";
    public const string BatterySlotName = "mod_battery";

    /// <summary>The slot name of cell 1, 2, 3 or 4: "mod_battery", "mod_battery_2"...</summary>
    public static string CellSlotName(int cell) => cell <= 1 ? BatterySlotName : $"{BatterySlotName}_{cell}";

    /// <summary>Is this one of our battery slot names?</summary>
    public static bool IsCellSlot(string? slot) =>
        slot is not null && (slot == BatterySlotName || slot.StartsWith(BatterySlotName + "_", StringComparison.Ordinal));

    /// <summary>The mod's own folder (config.json, devices.json).</summary>
    internal static string ModFolder = "";

    internal static ModConfig LoadedConfig = new(); // read by DeviceSlotPass
    private ModConfig _config = new();

    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        _config = LoadedConfig = LoadConfig();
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
        CreateMultimeter();
        CreateSealedCell();
        MakeTep300Tradeable();
        new MailPackPatch().Enable(); // packs sent by mail ("spt give", rewards) get their batteries
        if (LotsOfLootPackPatch.Target != null)
        {
            new LotsOfLootPackPatch().Enable();
            logger.Info($"{Tag} Lots of Loot found: its loot generator now fills battery packs fully.");
        }

        ClientConfigRouter.Config = _config;

        // F12 "Brutal Realistic": Component Wear must see our answer when it loads, so this goes in early.
        BrutalRealistic.Load();
        if (BrutalRealistic.Enabled)
        {
            if (ComponentWearBrutalPatch.Target != null)
            {
                new ComponentWearBrutalPatch().Enable();
                ComponentWearGogglePatch.Log = msg => logger.Info($"{Tag} {msg}");
                if (ComponentWearGogglePatch.Target != null) new ComponentWearGogglePatch().Enable();
                logger.Info($"{Tag} Brutal Realistic is ON: Component Wear's Optics and TacticalDevices will be forced on (its config.json is not changed).");
            }
            else logger.Info($"{Tag} Brutal Realistic is ON, but Component Wear is not installed: nothing to force.");
        }

        // 2c. Charging: the patch that charges batteries in the Charging Station's bays while the generator runs.
        BatteryCharger.Config = _config;
        BatteryCharger.Profiles = profileHelper;
        BatteryCharger.Time = timeUtil;
        BatteryCharger.Log = msg => logger.Info($"{Tag} {msg}");
        new ChargerHideoutUpdatePatch().Enable();

        // 2d. The Charging Station hideout area, and the patches that add it to profiles and let you take batteries out.
#if !SPT5 // 5.0: off until the client can show it (a vanilla client may fail on an unknown area type)
        ChargingStationArea.AddToDatabase(hideoutTable, localeTable, msg => logger.Info($"{Tag} {msg}"));
#endif
        ChargingStationProfilePatch.Log = msg => logger.Info($"{Tag} {msg}");
        ChargingStationProfilePatch.IsDeveloper = profileHelper.IsDeveloperAccount;
        new ChargingStationProfilePatch().Enable();
        ChargingStationTakeOutPatch.Output = eventOutputHolder;
        new ChargingStationTakeOutPatch().Enable();

        // 2e. Wireless devices: wireless bays (put in and take out with the sealed cell), and a cell for every wireless device.
        WirelessBays.Output = eventOutputHolder;
        WirelessBays.Inventory = inventoryHelper;
        WirelessBays.Log = WirelessCells.Log = msg => { if (_config.DebugLogging) logger.Info($"{Tag} {msg}"); };
        new WirelessBayPutPatch().Enable();
        new WirelessStashPatch().Enable();
        new WirelessLootPatch().Enable();

        // 3 and 4 (battery slots on devices, bot batteries) run later, in DeviceSlotPass,
        // so that devices from other mods are included.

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
            if (ApbsBotBatteryLootPatch.Target != null)
            {
                new ApbsBotBatteryLootPatch().Enable();
                logger.Info($"{Tag} Progressive Bot System found: its bots get spare batteries too.");
            }
            logger.Info($"{Tag} Bot spare batteries (scavs, PMCs, bosses, botSpareBatteryRoles): {_config.BotPocketBatteryChance}% in pockets/rig, " +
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

    /// <summary>Reads config.json from this mod's folder.</summary>
    private ModConfig LoadConfig()
    {
        var modFolder = ModFolder = modHelper.GetAbsolutePathToModFolder(Assembly.GetExecutingAssembly());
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
    /// The start of an "override" object for a cloned item. SPT copies every non-null value of it onto the clone.
    /// On 4.x an empty object is enough. On 5.0 many values are plain numbers and bools (never null), so an empty
    /// object would write 0 over the clone (stack size, size, weight). There we start from a copy of the source.
    /// </summary>
    private TemplateItemProperties Overrides(MongoId source) =>
#if SPT5
        cloner.Clone(templates.Items[source].Properties!)!;
#else
        new();
#endif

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
#if !SPT40
            NewItemName = b.ShortName,
#endif
            OverrideProperties = Overrides(b.CloneFrom) with
            {
                // Charge runs from 0 to 100, so it reads as a percentage.
                MaxResource = 100,
                Resource = 100,
            },
            HandbookParentId = ItemIds.HandbookElectronics,
            HandbookPriceRoubles = b.Price,
            FleaPriceRoubles = b.Price,
#if !SPT40 // SPT 4.0 always adds both
            AddToHandbook = true,
            AddToFleaPriceDb = true,
#endif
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

    /// <summary>The portable multimeter: a copy of the Gas analyzer (a BarterItem, so it can hold a charge) with a 0-100 charge.</summary>
    private void CreateMultimeter()
    {
        var result = customItemService.CreateItemFromClone(new NewItemFromCloneDetails
        {
            ItemTplToClone = ItemIds.GasAnalyzer,
            NewId = ItemIds.Multimeter,
            ParentId = ItemIds.ElectronicsCategory,
#if !SPT40
            NewItemName = BatteryDefinitions.MultimeterShortName,
#endif
            OverrideProperties = Overrides(ItemIds.GasAnalyzer) with { MaxResource = 100, Resource = 100 },
            HandbookParentId = ItemIds.HandbookElectronics,
            HandbookPriceRoubles = BatteryDefinitions.MultimeterPrice,
            FleaPriceRoubles = BatteryDefinitions.MultimeterPrice,
#if !SPT40
            AddToHandbook = true,
            AddToFleaPriceDb = true,
#endif
            Locales = new Dictionary<string, LocaleDetails>
            {
                ["en"] = new()
                {
                    Name = BatteryDefinitions.MultimeterName, ShortName = BatteryDefinitions.MultimeterShortName,
                    Description = BatteryDefinitions.MultimeterDescription,
                },
            },
        }, Assembly.GetExecutingAssembly());

        if (!result.Success)
            logger.Error($"{Tag} Failed to create the multimeter: {string.Join("; ", result.Errors ?? [])}");
        else if (_config.DebugLogging)
            logger.Info($"{Tag} Created '{BatteryDefinitions.MultimeterName}' ({ItemIds.Multimeter})");
    }

    /// <summary>The sealed cell inside wireless devices: a copy of the AA battery (it holds a charge), hidden from sale.</summary>
    private void CreateSealedCell()
    {
        var result = customItemService.CreateItemFromClone(new NewItemFromCloneDetails
        {
            ItemTplToClone = ItemIds.AABattery,
            NewId = ItemIds.SealedCell,
            ParentId = ItemIds.BatteryCategory,
#if !SPT40
            NewItemName = BatteryDefinitions.SealedCellName,
#endif
            OverrideProperties = Overrides(ItemIds.AABattery) with { MaxResource = 100, Resource = 100, CanSellOnRagfair = false },
            HandbookParentId = ItemIds.HandbookElectronics,
            HandbookPriceRoubles = 1000,
            FleaPriceRoubles = 1000,
#if !SPT40
            AddToHandbook = true,
            AddToFleaPriceDb = true,
#endif
            Locales = new Dictionary<string, LocaleDetails>
            {
                ["en"] = new() { Name = BatteryDefinitions.SealedCellName, ShortName = BatteryDefinitions.SealedCellName, Description = BatteryDefinitions.SealedCellDescription },
            },
        }, Assembly.GetExecutingAssembly());
        if (!result.Success) logger.Error($"{Tag} Failed to create the sealed cell: {string.Join("; ", result.Errors ?? [])}");
    }

    /// <summary>
    /// The real Peltor TEP-300 is wireless (devices.json), but ships with no trader and no flea access
    /// (vanilla CanSellOnRagfair is false and no trader carries it). Open both up instead of using a cloned item.
    /// </summary>
    private void MakeTep300Tradeable()
    {
        if (!templates.Items.TryGetValue(ItemIds.PeltorTep300, out var tep) || tep.Properties is null)
        {
            logger.Warning($"{Tag} Peltor TEP-300 not found: can't make it tradeable.");
            return;
        }
        tep.Properties.CanSellOnRagfair = true;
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
#if !SPT40
            NewItemName = pack.ShortName,
#endif
            OverrideProperties = Overrides(ItemIds.SimpleWallet) with
            {
                CanSellOnRagfair = false, // the flea market would list packs empty
            },
            HandbookParentId = ItemIds.HandbookElectronics,
            HandbookPriceRoubles = pack.Price,
            FleaPriceRoubles = pack.Price,
#if !SPT40
            AddToHandbook = true,
            AddToFleaPriceDb = true,
#endif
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
}
