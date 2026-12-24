using System.Reflection;
using HarmonyLib;
using SPTarkov.Reflection.Patching;
#if SPT40
using SPTarkov.Server.Core.Generators;
#else
using SPTarkov.Server.Core.Generators.Bot;
#endif
using SPTarkov.Server.Core.Generators.Loot;
using SPTarkov.Server.Core.Helpers.Bot;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Models.Spt.Bots;

namespace BatteriesRecharged.Server;

/// <summary>
/// Makes bots spawn with batteries in their powered devices.
///
/// After SPT has built a bot's whole inventory, every device with an empty battery slot gets one roll of
/// botDeviceBatteryChance. This works on the finished items, not on the bot files, so it also covers gear chosen by
/// loadout mods, spawn mods and weapon presets.
/// </summary>
public class BotDeviceFillPatch : AbstractPatch
{
    internal static ModConfig Config = new();
    internal static IReadOnlyDictionary<string, string[]> Devices = new Dictionary<string, string[]>(); // device ID → batteries that fit
    internal static Action<string>? Log; // only with debugLogging

    protected override MethodBase? GetTargetMethod() =>
        AccessTools.Method(typeof(BotInventoryGenerator), nameof(BotInventoryGenerator.GenerateInventory));

    // Inventories this class has already filled (by list reference), so the later hook (BotFinishedPatch) does not roll twice.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<List<Item>, object> Done = new();

    [PatchPostfix]
    public static void Postfix(BotGenerationDetails botGenerationDetails, BotBaseInventory __result)
    {
        if (__result?.Items is not { } items) return;
        Done.AddOrUpdate(items, true);
        Fill(botGenerationDetails.RoleLowercase, items);
    }

    /// <summary>
    /// The same fill for a bot that is finished: every bot that SPT sends to the game passes BotController, whatever
    /// generator a loadout mod used for its inventory. Only inventories this class has not seen yet are filled.
    /// Returns false if the inventory was filled before.
    /// </summary>
    internal static bool FillOnce(string? role, List<Item>? items)
    {
        if (items is null || Done.TryGetValue(items, out _)) return false;
        Done.AddOrUpdate(items, true);
        Fill(role ?? "", items);
        return true;
    }

    private static void Fill(string role, List<Item> items)
    {
        var filled = items.Where(i => BatteriesRechargedMod.IsCellSlot(i.SlotId))
            .Select(i => (i.ParentId, i.SlotId)).ToHashSet();
        var batteries = new List<Item>();
        var empty = 0;
        foreach (var device in items)
        {
            if (!Devices.TryGetValue(device.Template.ToString(), out var fits)) continue;
            var cells = ClientConfigRouter.DeviceCells.GetValueOrDefault(device.Template.ToString(), 1);
            var options = BotBatteriesFor(fits);
            var template = options[Random.Shared.Next(options.Length)]; // one size per device; the cells match
            var counted = false;
            if (WirelessCells.Devices.Contains(device.Template.ToString()))
            {
                // Wireless: the cell is part of the device, so a bot always has it (charged by tier).
                if (!filled.Contains((device.Id.ToString(), BatteriesRechargedMod.BatterySlotName)))
                    batteries.Add(WirelessCells.NewCell(device.Id.ToString(), BotBatteryChargePatch.RollCharge(role, spare: false)));
                continue;
            }
            for (var cell = 1; cell <= cells; cell++)
            {
                var slot = BatteriesRechargedMod.CellSlotName(cell);
                if (filled.Contains((device.Id.ToString(), slot))) continue;
                if (!counted) { empty++; counted = true; }
                if (Random.Shared.NextDouble() * 100 >= Config.BotDeviceBatteryChance) continue;
                batteries.Add(new Item
                {
                    Id = new MongoId(),
                    Template = template,
                    ParentId = device.Id.ToString(),
                    SlotId = slot,
                    Upd = new Upd { Resource = BotBatteryChargePatch.RollCharge(role, spare: false) },
                });
            }
        }

        items.AddRange(batteries);
        if (empty > 0) Log?.Invoke($"Bot devices: {role}, filled {batteries.Count} of {empty}.");
    }

    /// <summary>Bots use disposable batteries, unless a device only takes rechargeables (like 18650 lights).</summary>
    private static string[] BotBatteriesFor(string[] fits)
    {
        var rechargeable = BatteryDefinitions.NewBatteries.Where(b => b.Rechargeable).Select(b => b.Id).ToHashSet();
        var disposable = fits.Where(id => !rechargeable.Contains(id)).ToArray();
        return disposable.Length > 0 ? disposable : fits;
    }
}

/// <summary>
/// A headset's only slot is our battery slot. SPT tries to fill that slot when it equips a bot, finds no list of
/// mods for it and logs "lacks a mod slot pool" every time. BotDeviceFillPatch fills the slot, so SPT can skip it.
/// </summary>
public class BotBatteryOnlySlotPatch : AbstractPatch
{
    protected override MethodBase? GetTargetMethod() =>
        AccessTools.Method(typeof(BotEquipmentModGenerator), nameof(BotEquipmentModGenerator.GenerateModsForEquipment));

    [PatchPrefix]
    public static bool Prefix(List<Item> equipment, TemplateItem parentTemplate, GenerateEquipmentProperties settings,
        ref List<Item> __result)
    {
        if (!OnlyOurSlot(parentTemplate, settings.ModPool)) return true;
        __result = equipment;
        return false;
    }

    /// <summary>True if the bot has no mod list for this item and the item's only slot is our battery slot.</summary>
    internal static bool OnlyOurSlot(TemplateItem template, Dictionary<MongoId, Dictionary<string, HashSet<MongoId>>>? pool) =>
        pool is not null && !pool.ContainsKey(template.Id) &&
        template.Properties?.Slots?.All(s => BatteriesRechargedMod.IsCellSlot(s.Name)) == true;
}

/// <summary>
/// The same skip for Progressive Bot System (APBS), which has its own copy of SPT's generator.
/// Found by name, so the mod works without APBS.
/// </summary>
public class ApbsBotBatteryOnlySlotPatch : AbstractPatch
{
    private const string Generator = "ProgressiveBotSystem.Generators.CustomBotEquipmentModGenerator";

    internal static MethodBase? Target =>
        AccessTools.TypeByName(Generator) is { } type ? AccessTools.Method(type, "GenerateModsForEquipment") : null;

    protected override MethodBase? GetTargetMethod() => Target;

    // APBS's settings type isn't referenced, so its ModPool is read by reflection.
    [PatchPrefix]
    public static bool Prefix(List<Item> equipment, TemplateItem parentTemplate, object settings, ref List<Item> __result)
    {
        var pool = Traverse.Create(settings).Property("ModPool").GetValue() as Dictionary<MongoId, Dictionary<string, HashSet<MongoId>>>;
        if (!BotBatteryOnlySlotPatch.OnlyOurSlot(parentTemplate, pool)) return true;
        __result = equipment;
        return false;
    }
}

/// <summary>
/// The last point every bot passes before SPT sends it to the game (BotController.TryGenerateSingleBot). Here we
/// catch bots whose inventory a loadout mod built without BotInventoryGenerator: devices still get batteries.
/// Arguments are read by position and type, so the patch survives a renamed parameter (4.0 and 4.1).
/// </summary>
public class BotFinishedPatch : AbstractPatch
{
    internal static MethodBase? Target =>
        AccessTools.Method(typeof(SPTarkov.Server.Core.Controllers.BotController), "TryGenerateSingleBot");

    protected override MethodBase? GetTargetMethod() => Target;

    [PatchPostfix]
    public static void Postfix(object[] __args, BotBase? __result)
    {
        if (__result?.Inventory?.Items is not { } items) return;
        var details = __args.OfType<BotGenerationDetails>().FirstOrDefault();
        var role = details?.RoleLowercase ?? __result.Info?.Settings?.Role?.ToLowerInvariant();
        BotDeviceFillPatch.FillOnce(role, items);
        BotDeviceWear.Apply(role, items);
    }
}

/// <summary>
/// Runs after SPT works out the starting values ("upd") of an item it gives a bot.
/// For batteries, it sets a random charge based on the bot's tier (scav, pmc, elite, boss... from config),
/// using one range for batteries inside devices and another for spares.
/// </summary>
public class BotBatteryChargePatch : AbstractPatch
{
    private static ModConfig _config = new();
    private static readonly Dictionary<string, BotChargeTier> TierCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object CacheLock = new();

    public static ModConfig Config
    {
        get => _config;
        set { _config = value; lock (CacheLock) TierCache.Clear(); }
    }

    private static readonly HashSet<string> BatteryIds =
        [..BatteryDefinitions.NewBatteries.Select(b => b.Id), ..BatteryDefinitions.VanillaBatteries];

    protected override MethodBase? GetTargetMethod() =>
        AccessTools.Method(typeof(BotGeneratorHelper), nameof(BotGeneratorHelper.GenerateExtraPropertiesForItem));

    // SPT calls this with forceStackObjectsCount = true for loot and worn gear, and false for items inside other items.
    [PatchPostfix]
    public static void Postfix(TemplateItem? itemTemplate, string? botRole, bool forceStackObjectsCount, ref Upd? __result)
    {
        if (itemTemplate is null || !BatteryIds.Contains(itemTemplate.Id)) return;

        __result ??= new Upd();
        __result.Resource = RollCharge(botRole, forceStackObjectsCount);
    }

    /// <summary>A random charge for a bot's battery: a spare (loot) or one inside a device.</summary>
    internal static UpdResource RollCharge(string? role, bool spare)
    {
        var tier = TierFor(role);
        double value;
        if (Random.Shared.NextDouble() * 100 < tier.FullChance)
        {
            value = 100;
        }
        else
        {
            var (min, max) = spare ? (tier.SpareMin, tier.SpareMax) : (tier.DeviceMin, tier.DeviceMax);
            min = Math.Clamp(min, 0, 100);
            max = Math.Clamp(Math.Max(min, max), 0, 100);
            value = Math.Round(min + Random.Shared.NextDouble() * (max - min));
        }

        return new UpdResource { Value = value, UnitsConsumed = 0 };
    }

    /// <summary>
    /// Finds the tier for a bot role: an exact name match first, then the longest matching "prefix*" pattern,
    /// then the "default" tier. Results are cached, since bots are generated often.
    /// </summary>
    public static BotChargeTier TierFor(string? role)
    {
        role ??= "";
        lock (CacheLock)
        {
            if (TierCache.TryGetValue(role, out var cached)) return cached;

            var tiers = _config.BotBatteryTiers ?? [];
            var tier = tiers.Values.FirstOrDefault(t => t.Roles.Any(r => !r.EndsWith('*') && r.Equals(role, StringComparison.OrdinalIgnoreCase)))
                ?? tiers.Values
                    .SelectMany(t => t.Roles.Where(r => r.EndsWith('*')).Select(r => (Tier: t, Prefix: r.TrimEnd('*'))))
                    .Where(x => role.StartsWith(x.Prefix, StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(x => x.Prefix.Length)
                    .Select(x => x.Tier)
                    .FirstOrDefault()
                ?? tiers.GetValueOrDefault("default")
                ?? new BotChargeTier();

            TierCache[role] = tier;
            return tier;
        }
    }
}

/// <summary>
/// Spare batteries on scavs, PMCs and bosses. Two separate rolls per bot, after SPT has given it its loot:
/// - pockets or rig: botPocketBatteryChance, for every bot;
/// - backpack: botBackpackBatteryChance, for a bot that has one.
/// Scavs and PMCs: the pocket roll gives a loose battery; the backpack roll gives a loose battery or a sealed pack
/// (half and half). Bosses: both rolls give a rechargeable battery or a sealed pack (half and half).
/// A roll per bot gives fixed odds. Loot pool weights can't: PMC loot isn't made from the bot files, and the
/// vanilla AA weights they'd copy are close to zero.
/// </summary>
public class BotBatteryLootPatch : AbstractPatch
{
    internal static ModConfig Config = new();
    internal static BotGeneratorHelper? Helper;
    internal static Action<string>? Log; // only with debugLogging

    private static bool IsBoss(string role) =>
        role.StartsWith("boss", StringComparison.OrdinalIgnoreCase) || role.Equals("sectantPriest", StringComparison.OrdinalIgnoreCase);

    private static bool CarriesSpares(string role) =>
        Config.BotSpareBatteryRoles?.Any(p => p.EndsWith('*')
            ? role.StartsWith(p[..^1], StringComparison.OrdinalIgnoreCase)
            : role.Equals(p, StringComparison.OrdinalIgnoreCase)) == true;

    protected override MethodBase? GetTargetMethod() =>
        AccessTools.Method(typeof(BotLootGenerator), nameof(BotLootGenerator.GenerateLoot));

    [PatchPostfix]
    public static void Postfix(MongoId botId, BotGenerationDetails botGenerationDetails, BotBaseInventory botInventory)
    {
        FillEmptyPacks(botGenerationDetails.RoleLowercase, botInventory);

        var role = botGenerationDetails.RoleLowercase;
        if (Helper is null || role is null) return;
        var boss = IsBoss(role);
        // Some spawn mods give PMCs other role names, so the PMC flag counts too.
        if (!boss && !botGenerationDetails.IsPmc && !CarriesSpares(role)) return;

        if (Rolled(Config.BotPocketBatteryChance))
        {
            HashSet<EquipmentSlots> slots = Random.Shared.Next(2) == 0
                ? [EquipmentSlots.Pockets, EquipmentSlots.TacticalVest]
                : [EquipmentSlots.TacticalVest, EquipmentSlots.Pockets];
            Give(botId, role, boss, pack: boss && Random.Shared.Next(2) == 0, slots, "pockets/rig", botInventory);
        }

        if (botInventory.Items?.Any(i => i.SlotId == nameof(EquipmentSlots.Backpack)) == true && Rolled(Config.BotBackpackBatteryChance))
            Give(botId, role, boss, pack: Random.Shared.Next(2) == 0, [EquipmentSlots.Backpack], "backpack", botInventory);
    }

    /// <summary>A pack that SPT or another mod put in a bot's loot comes without its batteries: add them.</summary>
    private static void FillEmptyPacks(string? role, BotBaseInventory inventory)
    {
        if (inventory.Items is not { } items) return;
        foreach (var (root, pack, count) in LootPackCheckPatch.ShortPacks(items))
        {
            items.RemoveAll(i => i.ParentId == root.Id.ToString());
            items.AddRange(LootAndTraders.PackContents(pack, root.Id, randomIds: true));
            LootPackCheckPatch.Log?.Invoke($"Filled a bot pack: '{pack.Name}' had {count} of {pack.Count} batteries ({role}).");
        }
    }

    private static bool Rolled(double chance) => Random.Shared.NextDouble() * 100 < chance;

    /// <summary>Adds a sealed pack, or one loose battery (a rechargeable one for a boss).</summary>
    private static void Give(MongoId botId, string role, bool boss, bool pack, HashSet<EquipmentSlots> slots, string where,
        BotBaseInventory inventory)
    {
        var rootId = new MongoId();
        List<Item> items;
        if (pack)
        {
            var definition = Pick(BatteryDefinitions.SpawnPacks.ToArray(), p => p.LootWeight);
            items = [new Item { Id = rootId, Template = definition.Id }];
            items.AddRange(LootAndTraders.PackContents(definition, rootId, randomIds: true)); // full
        }
        else
        {
            var loose = BatteryDefinitions.SpawnBatteries.Where(b => !boss || b.Rechargeable).Select(b => (b.Id, Weight: b.LootWeight))
                .Concat(boss ? [] : BatteryDefinitions.VanillaBatteries.Select(v => (Id: v, Weight: 1.0))).ToArray();
            var id = Pick(loose, b => b.Weight).Id;
            items = [new Item { Id = rootId, Template = id, Upd = new Upd { Resource = BotBatteryChargePatch.RollCharge(role, spare: true) } }];
        }

        var result = Helper!.AddItemWithChildrenToEquipmentSlot(botId, slots, rootId, items[0].Template, items, inventory);
        Log?.Invoke($"Bot battery loot: {role}, {where}, {items[0].Template}: {result}");
    }

    private static T Pick<T>(IReadOnlyList<T> options, Func<T, double> weight)
    {
        var roll = Random.Shared.NextDouble() * options.Sum(weight);
        foreach (var option in options)
            if ((roll -= weight(option)) < 0) return option;
        return options[^1];
    }
}

/// <summary>
/// Progressive Bot System (APBS) builds bot loot with its own generator, so SPT's GenerateLoot never runs for its bots.
/// Found by name: does nothing without that mod.
/// </summary>
public class ApbsBotBatteryLootPatch : AbstractPatch
{
    internal static MethodBase? Target =>
        AccessTools.TypeByName("ProgressiveBotSystem.Generators.CustomBotLootGenerator") is { } type ? AccessTools.Method(type, "GenerateLoot") : null;

    protected override MethodBase? GetTargetMethod() => Target;

    [PatchPostfix]
    public static void Postfix(MongoId botId, BotGenerationDetails botGenerationDetails, BotBaseInventory botInventory) =>
        BotBatteryLootPatch.Postfix(botId, botGenerationDetails, botInventory);
}
