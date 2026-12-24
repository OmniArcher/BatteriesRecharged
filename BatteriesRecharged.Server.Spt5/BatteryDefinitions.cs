namespace BatteriesRecharged.Server;

/// <summary>One battery type the mod adds.</summary>
public record BatteryDefinition(
    string Id,
    string Name,
    string ShortName,
    string Description,
    double Price,
    bool Rechargeable,
    double LootWeight,          // spawn chance as a loose single in containers/bots, compared to a vanilla AA Battery (1.0 = as common as AA)
    TraderOffer[] Offers,       // which traders sell it
    string CloneFrom = ItemIds.AABattery,
    bool RedDotOnly = false);   // only red dots take it: not in loot or at traders while enableRedDots is off

/// <summary>
/// A sealed pack of disposable batteries. It's a small container holding Count batteries in a GridW x GridH grid.
/// LootAnchor: the pack spawns wherever this vanilla item spawns, at LootWeight times its weight.
/// </summary>
public record PackDefinition(
    string Id,
    string BatteryId,
    int Count,
    int GridW,
    int GridH,
    string Name,
    string ShortName,
    string Description,
    double Price,
    double LootWeight,
    string LootAnchor,
    TraderOffer[] Offers,
    bool RedDotOnly = false);   // see BatteryDefinition

/// <summary>
/// One trader offer. Either a cash offer (Price in the trader's currency: roubles, or dollars for Peacekeeper)
/// or, when Barter is set, a barter: you pay with those items instead of money.
/// Stock is also the per-player limit ("X/Y left"), which resets when the trader restocks.
/// </summary>
public record TraderOffer(string TraderId, int LoyaltyLevel, double Price, int Stock, BarterCost[]? Barter = null)
{
    public bool IsBarter => Barter is { Length: > 0 };
}

/// <summary>One item (and how many) you hand over in a barter.</summary>
public record BarterCost(string ItemId, int Count);

/// <summary>
/// The data tables for the mod: which batteries exist, and which devices take which batteries.
/// To add or adjust something, edit these lists. The rest of the code reads from them.
/// </summary>
public static class BatteryDefinitions
{
    // Mechanic is THE battery trader. His loyalty levels go 1-4; 4 is max.
    private const string Mechanic = "5a7c2eca46aef81a7ca2145d";

    /// <summary>A Mechanic offer for roubles, limited to `limit` per restock.</summary>
    private static TraderOffer Cash(int loyaltyLevel, double roubles, int limit) => new(Mechanic, loyaltyLevel, roubles, limit);

    /// <summary>A Mechanic barter, limited to `limit` per restock.</summary>
    private static TraderOffer Barter(int loyaltyLevel, int limit, params BarterCost[] cost) => new(Mechanic, loyaltyLevel, 0, limit, cost);

    /// <summary>One barter payment: count of item id.</summary>
    private static BarterCost Pay(string id, int count) => new(id, count);

    // Vanilla items used as barter payment.
    private const string Wires = "5c06779c86f77426e00dd782";            // Bundle of wires
    private const string Capacitors = "5c06782b86f77426df5407d2";       // Capacitors
    private const string LightBulb = "5d1b392c86f77425243e98fe";        // Light bulb
    private const string EnergySavingLamp = "590a3cd386f77436f20848cb"; // Energy-saving lamp
    private const string BrokenGPhone = "56742c324bdc2d150f8b456d";     // Broken GPhone smartphone
    private const string CircuitBoard = "590a3b0486f7743954552bdb";     // Printed circuit board
    private const string RechargeableBattery = "590a358486f77429692b2790"; // Rechargeable battery (the big one)
    private const string GreenBat = "5e2aedd986f7746d404f3aa4";         // GreenBat lithium battery
    private const string Powerbank = "5af0561e86f7745f5f3ad6ac";        // Portable Powerbank

    /// <summary>New batteries added by this mod. All of them use the AA Battery's 3D model for now.</summary>
    public static readonly BatteryDefinition[] NewBatteries =
    [
        new(ItemIds.CR123A, "CR123A lithium battery", "CR123A",
            "A 3V disposable lithium battery used in tactical flashlights, lasers, night vision devices and many other electronics.",
            900, Rechargeable: false, LootWeight: 0.6,
            Offers: []), // sold in packs
        new(ItemIds.CR2032, "CR2032 coin cell battery", "CR2032",
            "A small 3V disposable lithium coin cell. Common in compact reflex sights and other low-power electronics.",
            450, Rechargeable: false, LootWeight: 0.5,
            Offers: []), // sold in packs
        new(ItemIds.AAA, "AAA battery", "AAA batt.",
            "A small 1.5V disposable alkaline battery used in compact lights, lasers and headsets.",
            500, Rechargeable: false, LootWeight: 0.8,
            Offers: []), // sold in packs
        new(ItemIds.RCR123A, "RCR123A rechargeable lithium-ion battery", "RCR123A",
            "A rechargeable version of the CR123A. Fits the same devices. Can be recharged at a hideout Charging Station.",
            4500, Rechargeable: true, LootWeight: 0.15,
            Offers: [Barter(4, 2, Pay(GreenBat, 1))]),
        new(ItemIds.NiMH_AA, "Rechargeable AA NiMH battery", "NiMH AA",
            "A rechargeable nickel-metal hydride AA battery. Fits devices that take AA. Can be recharged at a hideout Charging Station.",
            3500, Rechargeable: true, LootWeight: 0.25,
            Offers: [Barter(4, 2, Pay(RechargeableBattery, 1))]),
        new(ItemIds.NiMH_AAA, "Rechargeable AAA NiMH battery", "NiMH AAA",
            "A rechargeable nickel-metal hydride AAA battery. Fits devices that take AAA. Can be recharged at a hideout Charging Station.",
            3000, Rechargeable: true, LootWeight: 0.25,
            Offers: [Barter(4, 2, Pay(Capacitors, 2))]),
        new(ItemIds.Li18650, "18650 lithium-ion battery", "18650",
            "A large rechargeable 3.7V lithium-ion cell used in high-output flashlights. Can be recharged at a hideout Charging Station.",
            6000, Rechargeable: true, LootWeight: 0.15,
            Offers: [Barter(4, 2, Pay(Powerbank, 1))]),
        // 5.0 only
        new(ItemIds.CR1632, "CR1632 coin cell battery", "CR1632",
            "A 3V disposable lithium coin cell, smaller across than a CR2032 but as thick. Used in some micro reflex sights.",
            500, Rechargeable: false, LootWeight: 0.25,
            Offers: [], RedDotOnly: true), // sold in packs
        new(ItemIds.CR1225, "CR1225 coin cell battery", "CR1225",
            "A very small 3V disposable lithium coin cell. Used in some closed-emitter pistol sights.",
            450, Rechargeable: false, LootWeight: 0.15,
            Offers: [], RedDotOnly: true), // sold in packs
        new(ItemIds.Lithium13N, "1/3N lithium battery", "1/3N",
            "A short, thick 3V disposable lithium cell, also sold as DL1/3N. Used in some tube red dot sights.",
            800, Rechargeable: false, LootWeight: 0.2,
            Offers: [], RedDotOnly: true), // sold in packs
    ];

    /// <summary>Packs of disposable batteries. Traders sell these instead of single disposable batteries.</summary>
    public static readonly PackDefinition[] Packs =
    [
        new(ItemIds.PackCR123A, ItemIds.CR123A, 2, 2, 1, "CR123A lithium battery 2-pack", "CR123A x2",
            "A sealed retail pack of two CR123A lithium batteries.",
            2000, LootWeight: 0.4, LootAnchor: ItemIds.AABattery,
            Offers: [Barter(3, 3, Pay(Capacitors, 1), Pay(EnergySavingLamp, 1)), Cash(4, 2400, 5)]),
        new(ItemIds.PackCR2032, ItemIds.CR2032, 2, 2, 1, "CR2032 coin cell 2-pack", "CR2032 x2",
            "A blister pack of two CR2032 coin cell batteries.",
            1000, LootWeight: 0.35, LootAnchor: ItemIds.AABattery,
            Offers: [Barter(2, 3, Pay(BrokenGPhone, 1)), Cash(4, 1300, 5)]),
        new(ItemIds.PackAAA, ItemIds.AAA, 4, 2, 2, "AAA battery 4-pack", "AAA x4",
            "A sealed retail pack of four AAA alkaline batteries.",
            2200, LootWeight: 0.5, LootAnchor: ItemIds.AABattery,
            Offers: [Barter(2, 3, Pay(Wires, 1), Pay(LightBulb, 1)), Cash(4, 2700, 5)]),
        new(ItemIds.PackAA, ItemIds.AABattery, 4, 2, 2, "AA battery 4-pack", "AA x4",
            "A sealed retail pack of four AA alkaline batteries.",
            2800, LootWeight: 0.5, LootAnchor: ItemIds.AABattery,
            Offers: [Barter(2, 3, Pay(Wires, 2)), Cash(4, 3200, 5)]),
        new(ItemIds.PackD, ItemIds.DBattery, 2, 2, 1, "D size battery 2-pack", "D x2",
            "A sealed retail pack of two D size batteries.",
            4600, LootWeight: 0.5, LootAnchor: ItemIds.DBattery,
            Offers: [Barter(3, 2, Pay(CircuitBoard, 1)), Cash(4, 5300, 4)]),
        // 5.0 only
        new(ItemIds.PackCR1632, ItemIds.CR1632, 2, 2, 1, "CR1632 coin cell 2-pack", "CR1632 x2",
            "A blister pack of two CR1632 coin cell batteries.",
            1100, LootWeight: 0.2, LootAnchor: ItemIds.AABattery,
            Offers: [Barter(3, 3, Pay(LightBulb, 1)), Cash(4, 1450, 5)], RedDotOnly: true),
        new(ItemIds.PackCR1225, ItemIds.CR1225, 2, 2, 1, "CR1225 coin cell 2-pack", "CR1225 x2",
            "A blister pack of two CR1225 coin cell batteries.",
            1000, LootWeight: 0.12, LootAnchor: ItemIds.AABattery,
            Offers: [Barter(3, 3, Pay(BrokenGPhone, 1)), Cash(4, 1300, 5)], RedDotOnly: true),
        new(ItemIds.Pack13N, ItemIds.Lithium13N, 2, 2, 1, "1/3N lithium battery 2-pack", "1/3N x2",
            "A blister pack of two 1/3N lithium batteries.",
            1800, LootWeight: 0.15, LootAnchor: ItemIds.AABattery,
            Offers: [Barter(3, 3, Pay(EnergySavingLamp, 1)), Cash(4, 2200, 5)], RedDotOnly: true),
    ];

    /// <summary>
    /// True when red dots need batteries (config.json enableRedDots). While false, the sizes that only red dots take
    /// still exist as items (profiles stay valid), but they are not in loot, on bots or at traders.
    /// </summary>
    public static bool RedDotsOn { get; set; }

    /// <summary>The new batteries that spawn and sell with the current settings.</summary>
    public static IEnumerable<BatteryDefinition> SpawnBatteries => NewBatteries.Where(b => RedDotsOn || !b.RedDotOnly);

    /// <summary>The packs that spawn and sell with the current settings.</summary>
    public static IEnumerable<PackDefinition> SpawnPacks => Packs.Where(p => RedDotsOn || !p.RedDotOnly);

    /// <summary>Finds the pack definition for an item ID, or null if it isn't a pack.</summary>
    public static PackDefinition? FindPack(string itemId) => Packs.FirstOrDefault(p => p.Id == itemId);

    // ---- Portable multimeter: a tool with its own charge that measures batteries (client: MEASURE) ----
    public const string MultimeterName = "Portable multimeter";
    public const string MultimeterShortName = "Multimeter";
    public const string MultimeterDescription =
        "A handheld digital multimeter with a rechargeable cell. Right-click a loose battery and select MEASURE to read its " +
        "voltage. Each reading uses a little of its own charge. Charge it in the Charging Station.";
    public const double MultimeterPrice = 28000;
    public const double MultimeterLootWeight = 0.25; // compared to the Gas analyzer in the same container

    public static readonly TraderOffer[] MultimeterOffers =
        [Barter(2, 1, Pay(ItemIds.GasAnalyzer, 1), Pay(Capacitors, 1)), Cash(3, 32000, 1)];

    /// <summary>Everything the Charging Station charges: the rechargeable batteries and the multimeter.</summary>
    public static readonly string[] ChargeableIds =
        [.. NewBatteries.Where(b => b.Rechargeable).Select(b => b.Id), ItemIds.Multimeter];

    /// <summary>Just the rechargeable batteries (no multimeter): what fits in a plain battery bay.</summary>
    public static readonly string[] RechargeableBatteryIds =
        [.. NewBatteries.Where(b => b.Rechargeable).Select(b => b.Id)];

    /// <summary>Existing Tarkov batteries that we turn into device batteries (they get a 0-100 charge).</summary>
    public static readonly string[] VanillaBatteries = [ItemIds.AABattery, ItemIds.DBattery];

    // ---- Battery "families": every battery that fits a given battery size ----
    public static readonly string[] AA      = [ItemIds.AABattery, ItemIds.NiMH_AA];
    public static readonly string[] AAA     = [ItemIds.AAA, ItemIds.NiMH_AAA];
    public static readonly string[] CR123A  = [ItemIds.CR123A, ItemIds.RCR123A];
    public static readonly string[] CR2032  = [ItemIds.CR2032];
    public static readonly string[] CR1632  = [ItemIds.CR1632];
    public static readonly string[] CR1225  = [ItemIds.CR1225];
    public static readonly string[] Lithium13N = [ItemIds.Lithium13N];
    public static readonly string[] Li18650 = [ItemIds.Li18650];
    public static readonly string[] D       = [ItemIds.DBattery];

    /// <summary>One device category and the battery its devices take by default.</summary>
    public record DeviceCategory(string CategoryName, string[] DefaultBatteries, bool IsRedDot = false);

    /// <summary>
    /// Every item whose category (or a parent category) matches one of these gets a battery slot.
    /// CategoryName is the internal Tarkov category name. This also catches devices added by other mods.
    /// </summary>
    public static readonly DeviceCategory[] Categories =
    [
        new("NightVision",       CR123A),
        new("ThermalVision",     CR123A),
        new("Flashlight",        CR123A),
        new("TacticalCombo",     CR123A),
        new("LightLaser",        CR123A),
        new("SpecialScope",      CR123A),  // thermal and night vision scopes
        new("Headphones",        AA),      // active headsets
        new("Collimator",        CR2032, IsRedDot: true),  // red dots and holos (only if enableRedDots)
        new("CompactCollimator", CR2032, IsRedDot: true),  // micro red dots (only if enableRedDots)
    ];

    /// <summary>
    /// Devices whose real-world version uses a different battery than their category default.
    /// Device ID → batteries that fit.
    /// </summary>
    public static readonly Dictionary<string, string[]> Overrides = new()
    {
        // NVGs
        ["57235b6f24597759bf5a30f1"] = AA,       // AN/PVS-14
        ["5c066e3a0db834001b7353f0"] = AA,       // Armasight N-15
        ["5c0696830db834001d23f5da"] = AA,       // PNV-10T
        ["67506ca81f18589016006aa6"] = AA,       // PNV-57E
        ["689b889473ebd6871805edd6"] = AA,       // PVS-31A

        // Flashlights
        ["59d790f486f77403cb06aec6"] = Li18650,  // Armytek Predator Pro
        ["57d17c5e2459775a5c57d17d"] = [..Li18650, ..CR123A], // Ultrafire WF-501B (takes either)
        ["646f62fee779812413011ab7"] = D,        // Zenit 2D
        // FlashlightOffhand's own lights (ignored when that mod isn't installed: these IDs are then not in the database)
        ["f71ac246dee7749e359f6bd8"] = D,        // Heavy duty D-cell flashlight
        ["0cab20c4186800efad329fe2"] = Li18650,  // 18650 strike-bezel flashlight

        // Tactical devices
        ["5d10b49bd7ad1a1a560708b0"] = AA,       // AN/PEQ-2
        ["5a7b483fe899ef0016170d15"] = AAA,      // SureFire XC1
        ["5cc9c20cd7f00c001336c65d"] = CR2032,   // NcSTAR Tactical Blue Laser
        ["5c079ed60db834001a66b372"] = CR2032,   // TT DLP Tactical Precision Laser

        // Scopes
        ["5a7c74b3e899ef0014332c29"] = AA,       // NSPU-M

        // Headsets
        ["5c165d832e2216398b5a7e36"] = AAA,      // Peltor Tactical Sport
        // Peltor TEP-300 is wireless (devices.json / BuiltInWireless): no slot, so no entry here.
        ["5e4d34ca86f774264f758330"] = AAA,      // Walker's Razor
        ["5645bcc04bdc2d363b8b4572"] = AAA,      // Peltor ComTac II
        ["628e4e576d783146b124c64d"] = AAA,      // Peltor ComTac IV Hybrid
        ["66b5f693acff495a294927e3"] = AAA,      // Peltor ComTac V
        ["66b5f6985891c84aab75ca76"] = AAA,      // Peltor ComTac VI
        ["69c1632ca078dbb51e0e31b5"] = AAA,      // Peltor ComTac VI (Black)
        ["69c163b17c7040819b086502"] = AAA,      // Peltor ComTac VI (Ranger Green)
        ["66b5f69ea7f72d197e70bcdb"] = AAA,      // TW EXFIL ComTac V
        ["66b5f6a28ca68c6461709ed8"] = AAA,      // TW EXFIL ComTac VI
        ["69c264c00f660b3f0d058fcf"] = AAA,      // TW EXFIL ComTac VI (Black)
        ["69c26593ea474c30ad069f8f"] = AAA,      // TW EXFIL ComTac VI (Ranger Green)
        ["5b432b965acfc47a8774094e"] = AAA,      // GSSh-01
        ["6033fa48ffd42c541047f728"] = AAA,      // OPSMEN Earmor M32
        ["693bb59250fafa102607aeb7"] = AAA,      // OPSMEN Earmor M32 (White)
        ["5aa2ba71e5b5b000137b758f"] = AAA,      // MSA Sordin Supreme PRO-X/L
        ["69d3c156cdeff2f448010e2e"] = AAA,      // Walker's Razor Digital (Molon Labe)
        ["6a56665a3b664c6b2c0d784a"] = AAA,      // Walker's Razor Slim (Woodland)
        ["6a566628d1d0c640e6034ebb"] = AAA,      // Walker's Razor Slim (Carbon Fiber)
        ["66b5f68de98be930d701c00e"] = AAA,      // Safariland Liberator HP 2.0 (FDE)
        ["69c14efe66c213ea750e1960"] = AAA,      // Safariland Liberator HP 2.0 (Black)
        ["69c14fa8b33aad3beb036878"] = AAA,      // Safariland Liberator HP 2.0 (MultiCam Black)
        ["69c139c022093da1c50a8808"] = AAA,      // Safariland Liberator HP 2.0 (MultiCam)
        ["6a5615d8a166c11ce900e1a6"] = AAA,      // Safariland Liberator HP 2.0 (Desert Tiger Stripe)
        ["5f60cd6cf2bcbb675b00dac6"] = AAA,      // Walker's XCEL 500BT

        // Red dots / holos (only used if enableRedDots)
        ["5c7d55de2e221644f31bff68"] = AA,       // Aimpoint CompM4
        ["6477772ea8a38bb2050ed4db"] = AA,       // SIG ROMEO7
        ["5d2da1e948f035477b1ce2ba"] = AA,       // Trijicon SRS-02
        ["570fd6c2d2720bc6458b457f"] = CR123A,   // EOTech 553
        ["558022b54bdc2dac148b458d"] = CR123A,   // EOTech EXPS3-0
        ["58491f3324597764bc48fa02"] = CR123A,   // EOTech XPS3-0
        ["584924ec24597768f12ae244"] = CR123A,   // EOTech XPS3-2
        ["5c07dd120db834001c39092d"] = CR123A,   // EOTech HHS-1
        ["5c0a2cec0db834001b7ce47d"] = CR123A,   // EOTech HHS-1 Tan
        ["59f9d81586f7744c7506ee62"] = CR123A,   // Vortex UH-1
        ["60a23797a37c940de7062d02"] = CR123A,   // SIG ROMEO8T
        ["5b30b0dc5acfc400153b7124"] = CR123A,   // Holosun HS401G5
        ["5c0505e00db834001b735073"] = AA,       // Valday PK-120 (1P87)
        ["6113d6c3290d254f5e6b27db"] = AA,       // BelOMO PK-AA
        ["622efbcb99f4ea1a4d6c9a15"] = AA,       // Hensoldt RV (G36 carry handle; real cell: 3.6V lithium in AA size)
        ["577d141e24597739c5255e01"] = CR1632,   // Burris FastFire 3
        ["68a5ac69b55a6b93c20a2bc7"] = CR1632,   // SwampFox Justice
        ["616442e4faa1272e43152193"] = CR1225,   // Aimpoint ACRO P-1
        ["61659f79d92c473c770213ee"] = Lithium13N, // Aimpoint PRO
    };

    /// <summary>One S&amp;M PRT radio: the batteries that fit, and hours on one full battery while it is switched on.</summary>
    public record RadioDefinition(string[] Batteries, double Hours);

    /// <summary>
    /// S&amp;M PRT's portable radios (category "Radio"). They have no game category we could match, so they are listed by ID.
    /// Battery size and runtime are PRT's own numbers. PRT asks for two cells in some radios; we use one slot, as for
    /// every other device. Ignored when PRT isn't installed (these IDs are then not in the database).
    /// </summary>
    public static readonly Dictionary<string, RadioDefinition> Radios = new()
    {
        ["6d6f645f726164696f303033"] = new(AA, 8.0),
        ["6d6f645f726164696f303130"] = new(AA, 8.0),
        ["6d6f645f726164696f303031"] = new(AA, 7.0),
        ["6d6f645f726164696f303131"] = new(AA, 7.0),
        ["6d6f645f726164696f303034"] = new(AA, 6.0),
        ["6d6f645f726164696f303132"] = new(AA, 6.0),
        ["6d6f645f726164696f303035"] = new(CR123A, 5.0),
        ["6d6f645f726164696f303133"] = new(CR123A, 5.0),
        ["6d6f645f726164696f303036"] = new(CR123A, 4.0),
        ["6d6f645f726164696f303037"] = new(CR123A, 4.0),
        ["6d6f645f726164696f303038"] = new(CR123A, 3.0),
        ["6d6f645f726164696f303032"] = new(CR123A, 3.0),
        ["6d6f645f726164696f303039"] = new(CR123A, 2.5),
    };

    public const string RadioCategory = "Radio";

    // ---- Wireless class: devices with a sealed built-in cell instead of battery slots ----
    public const string SealedCellName = "Sealed cell";
    public const string SealedCellDescription =
        "The sealed rechargeable cell inside a wireless device. It cannot be taken out. Charge the whole device on a wireless bay " +
        "of the Charging Station (level 2).";
    /// <summary>Mechanic offers for the real Peltor TEP-300 (it ships with no trader by default).</summary>
    public static readonly TraderOffer[] Tep300Offers =
        [Barter(2, 2, Pay(BrokenGPhone, 1), Pay(Capacitors, 1)), Cash(3, 58000, 2)];
    /// <summary>Wireless devices we ship: item ID, category, runtime hours (null = the category's). devices.json can add more.</summary>
    public static readonly Dictionary<string, (string Category, double? Hours)> BuiltInWireless = new()
    {
        [ItemIds.PeltorTep300] = ("Headphones", null),
        [ItemIds.FlirRs32] = ("SpecialScope", null),
        [ItemIds.UltimaCamera] = ("ThermalVision", null),
        [ItemIds.CycloneShakhin] = ("SpecialScope", null),
    };

    /// <summary>Devices in a matching category that should NOT get a battery slot.</summary>
    public static readonly HashSet<string> Excluded =
    [
        "5cebec38d7f00c00110a652a", // FN P90 Ring Sight
        "688a0b38467521f9080693a3", // Meprolight M21 (fibre optic and tritium)
        "618a5d5852ecee1505530b2a", // NPZ PK1 Obzor (lit by daylight, no power source)
    ];

    /// <summary>
    /// Powered sights whose reticle does not need the battery: etched in the glass, or lit by daylight with the battery
    /// only for extra light. With a dead or missing battery the reticle stays visible, but unlit. devices.json can add or
    /// change devices with "etched". Red dots and holographic sights are NOT here: their reticle is only light.
    /// </summary>
    public static readonly HashSet<string> Etched =
    [
        "622efbcb99f4ea1a4d6c9a15", // Hensoldt RV: daylight in the day, battery at night
    ];
}
