using System.Text.Json.Serialization;

namespace BatteriesRecharged.Server;

/// <summary>
/// The shape of config.json. Each property here matches one setting in the file.
/// If a setting is missing from the file, the default value written here is used.
/// </summary>
public class ModConfig
{
    /// <summary>If true, red dots and holo sights also need batteries.</summary>
    [JsonPropertyName("enableRedDots")]
    public bool EnableRedDots { get; set; } = false;

    /// <summary>Scales how fast all batteries drain. 1.0 = normal, 2.0 = twice as fast, 0.5 = half as fast.</summary>
    [JsonPropertyName("drainMultiplier")]
    public double DrainMultiplier { get; set; } = 1.0;

    /// <summary>
    /// How many hours a fresh battery (100 charge) powers a device that's switched on, per device category.
    /// The drainMultiplier above applies on top (2.0 = batteries last half as long).
    /// Devices only drain in raid, while they're on. Scopes and red dots also drain on your back if they're on; the
    /// motion-activated Leupold DeltaPoint only while its weapon is in your hands.
    /// </summary>
    [JsonPropertyName("deviceRuntimeHours")]
    public Dictionary<string, double> DeviceRuntimeHours { get; set; } = new()
    {
        ["NightVision"] = 3,
        ["ThermalVision"] = 3,
        ["SpecialScope"] = 2,
        ["Flashlight"] = 5,
        ["TacticalCombo"] = 5,
        ["LightLaser"] = 5,
        ["Headphones"] = 10,
        ["Collimator"] = 30,
        ["CompactCollimator"] = 30,
    };

    /// <summary>
    /// What a worn active headset sounds like when its battery is dead. A dead headset still covers your ears:
    /// "None" = no hearing boost, normal hearing; "Low" = slightly muffled (like a light helmet); "High" = heavily muffled.
    /// </summary>
    [JsonPropertyName("deadHeadsetMuffle")]
    public string DeadHeadsetMuffle { get; set; } = "Low";

    /// <summary>
    /// true = headsets have an On / Off switch and only drain while on. false = always on (and draining) while worn.
    /// </summary>
    [JsonPropertyName("headsetPowerSwitch")]
    public bool HeadsetPowerSwitch { get; set; } = true;

    /// <summary>Scales how often the new batteries spawn as loot. 1.0 = normal, 0 = never.</summary>
    [JsonPropertyName("lootMultiplier")]
    public double LootMultiplier { get; set; } = 1.0;

    /// <summary>If true, traders (Mechanic, Peacekeeper) sell the new batteries.</summary>
    [JsonPropertyName("addTraderOffers")]
    public bool AddTraderOffers { get; set; } = true;

    /// <summary>Chance (0-100) that a bot's powered device spawns with a battery in it.</summary>
    [JsonPropertyName("botDeviceBatteryChance")]
    public double BotDeviceBatteryChance { get; set; } = 100;

    /// <summary>Chance (0-100) that a scav, PMC or boss has a spare in its pockets or rig.</summary>
    [JsonPropertyName("botPocketBatteryChance")]
    public double BotPocketBatteryChance { get; set; } = 10;

    /// <summary>Chance (0-100), rolled separately, that a bot with a backpack has a spare in it.</summary>
    [JsonPropertyName("botBackpackBatteryChance")]
    public double BotBackpackBatteryChance { get; set; } = 40;

    /// <summary>
    /// Bot roles that can carry spare batteries ("ruaf*" means every role starting with "ruaf").
    /// PMCs and bosses always can, whatever this list says.
    /// </summary>
    [JsonPropertyName("botSpareBatteryRoles")]
    public List<string> BotSpareBatteryRoles { get; set; } =
    [
        "assault", "assaultGroup", "cursedAssault", "marksman", "pmcBEAR", "pmcUSEC", "pmcBot",
        "blackDiv*", "ruaf*", "remnant*", "followerUntar*", // custom bot types from other mods
    ];

    /// <summary>
    /// Battery charge for bots, by tier. Each tier lists the bot roles it covers ("boss*" means every role
    /// starting with "boss"). An exact role name beats a "*" pattern. Roles that match no tier use "default".
    /// </summary>
    [JsonPropertyName("botBatteryTiers")]
    public Dictionary<string, BotChargeTier> BotBatteryTiers { get; set; } = new()
    {
        ["scav"] = new()
        {
            Roles = ["assault", "marksman", "crazyAssaultEvent", "cursedAssault", "assaultGroup", "infected*"],
            DeviceMin = 5, DeviceMax = 50, SpareMin = 20, SpareMax = 80, FullChance = 0,
        },
        ["pmc"] = new()
        {
            Roles = ["pmcUSEC", "pmcBEAR", "usec", "bear"],
            DeviceMin = 30, DeviceMax = 90, SpareMin = 60, SpareMax = 100, FullChance = 15,
            WearChance = 25, WearMin = 30, WearMax = 90,
        },
        ["elite"] = new()
        {
            Roles = ["pmcBot", "exUsec", "follower*", "sectant*", "arenaFighter*", "tagillaHelperAgro"],
            DeviceMin = 50, DeviceMax = 95, SpareMin = 70, SpareMax = 100, FullChance = 30,
            WearChance = 15, WearMin = 40, WearMax = 90,
        },
        ["boss"] = new()
        {
            Roles = ["boss*", "sectantPriest"],
            DeviceMin = 70, DeviceMax = 100, SpareMin = 85, SpareMax = 100, FullChance = 60,
            WearChance = 10, WearMin = 60, WearMax = 100,
        },
        ["default"] = new()
        {
            Roles = [],
            DeviceMin = 20, DeviceMax = 90, SpareMin = 70, SpareMax = 100, FullChance = 10,
        },
    };

    /// <summary>
    /// Real-time hours (with the hideout generator running) for the Charging Station to charge a battery from 0 to 100,
    /// per battery type (by short name). Batteries not listed here use chargerHoursToFull.
    /// </summary>
    [JsonPropertyName("batteryChargeHours")]
    public Dictionary<string, double> BatteryChargeHours { get; set; } = new()
    {
        ["RCR123A"] = 2,
        ["NiMH AA"] = 3,
        ["NiMH AAA"] = 2,
        ["18650"] = 4,
        ["Multimeter"] = 4,
        ["Sealed cell"] = 2,
    };

    /// <summary>Hours to full charge for any rechargeable battery not listed in batteryChargeHours.</summary>
    [JsonPropertyName("chargerHoursToFull")]
    public double ChargerHoursToFull { get; set; } = 4;

    /// <summary>Hours from 0 to 100 for one battery type (looked up by its short name, e.g. "NiMH AA").</summary>
    public double ChargeHoursFor(string batteryId)
    {
        var shortName = batteryId == ItemIds.Multimeter
            ? BatteryDefinitions.MultimeterShortName
            : batteryId == ItemIds.SealedCell
                ? BatteryDefinitions.SealedCellName
                : BatteryDefinitions.NewBatteries.FirstOrDefault(b => b.Id == batteryId)?.ShortName;
        var hours = shortName is not null && BatteryChargeHours.TryGetValue(shortName, out var h) ? h : ChargerHoursToFull;
        return Math.Max(0.01, hours);
    }

    /// <summary>
    /// true = players may use the test tools in their F12 menu: drain and recharge speed, "DEBUG: SET CHARGE", test kit, status overlay.
    /// false = those tools do nothing (the server also refuses their requests). Use false for a shared Fika server.
    /// </summary>
    [JsonPropertyName("allowClientTestSettings")]
    public bool AllowClientTestSettings { get; set; } = false;

    /// <summary>Charge (0-100) the multimeter uses for one reading.</summary>
    [JsonPropertyName("multimeterUsePercent")]
    public double MultimeterUsePercent { get; set; } = 2;

    /// <summary>Intellect skill points for one reading (100 points = 1 level). 0 = none.</summary>
    [JsonPropertyName("multimeterIntellectXp")]
    public double MultimeterIntellectXp { get; set; } = 2;

    /// <summary>
    /// true = the mod wears bots' powered devices itself (chance and range per tier, in botBatteryTiers), and replaces
    /// Component Wear's own wear on them. Only devices with a durability are worn: turn on Component Wear's Optics and
    /// TacticalDevices (or the F12 "Brutal Realistic" option).
    /// </summary>
    [JsonPropertyName("botDeviceWearEnabled")]
    public bool BotDeviceWearEnabled { get; set; } = true;

    /// <summary>Print extra details to the server log. Turn it on before you report a bug.</summary>
    [JsonPropertyName("debugLogging")]
    public bool DebugLogging { get; set; } = false;
}

/// <summary>One bot tier's battery charge settings (all values 0-100).</summary>
public class BotChargeTier
{
    /// <summary>Bot roles in this tier. A trailing "*" matches any role starting with that text.</summary>
    [JsonPropertyName("roles")] public List<string> Roles { get; set; } = [];

    /// <summary>Charge range of batteries inside the bot's devices (NVGs, lights, headsets...).</summary>
    [JsonPropertyName("deviceMin")] public double DeviceMin { get; set; } = 20;
    [JsonPropertyName("deviceMax")] public double DeviceMax { get; set; } = 90;

    /// <summary>Charge range of spare batteries in the bot's backpack.</summary>
    [JsonPropertyName("spareMin")] public double SpareMin { get; set; } = 70;
    [JsonPropertyName("spareMax")] public double SpareMax { get; set; } = 100;

    /// <summary>% chance that any one battery is completely full (100), whatever the ranges above say.</summary>
    [JsonPropertyName("fullChance")] public double FullChance { get; set; } = 0;

    /// <summary>% chance that one of the bot's powered devices is worn (needs Component Wear's Optics / TacticalDevices).</summary>
    [JsonPropertyName("wearChance")] public double WearChance { get; set; } = 40;

    /// <summary>Condition range (% of the maximum) of a worn device. Below the client's "Damage effects start below" (50) it flickers.</summary>
    [JsonPropertyName("wearMin")] public double WearMin { get; set; } = 5;
    [JsonPropertyName("wearMax")] public double WearMax { get; set; } = 70;
}
