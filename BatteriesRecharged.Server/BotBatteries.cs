using System.Reflection;
using HarmonyLib;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.Generators.Loot;
using SPTarkov.Server.Core.Helpers.Bot;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Models.Spt.Bots;
using SPTarkov.Server.Core.Models.Spt.Tables;

namespace BatteriesRecharged.Server;

/// <summary>
/// Makes bots spawn with batteries in their powered devices.
///
/// SPT fills a bot's gear slots using two things per bot type:
///  - a "mod pool": for each item, which items can go in each of its slots
///  - spawn chances: for each slot name, the % chance it gets filled
/// Our new "mod_battery" slot isn't in either, so we add it to both.
/// </summary>
public static class BotBatteries
{
    /// <summary>Returns how many bot types were changed.</summary>
    public static int Apply(BotTable bots, IReadOnlyDictionary<string, string[]> slottedDevices, ModConfig config)
    {
        var changedTypes = 0;
        foreach (var bot in bots.Types.Values)
        {
            var inventory = bot?.BotInventory;
            if (inventory?.Mods is null) continue;

            // Every item this bot type could carry: equipment it can wear, plus anything in its mod pools.
            var carried = new HashSet<string>();
            if (inventory.Equipment is not null)
                foreach (var pool in inventory.Equipment.Values)
                    foreach (var tpl in pool.Keys) carried.Add(tpl);
            foreach (var (parent, slots) in inventory.Mods)
            {
                carried.Add(parent);
                foreach (var options in slots.Values)
                    foreach (var tpl in options) carried.Add(tpl);
            }

            var added = 0;
            foreach (var tpl in carried)
            {
                if (!slottedDevices.TryGetValue(tpl, out var batteries)) continue;
                var deviceId = new MongoId(tpl);
                if (!inventory.Mods.TryGetValue(deviceId, out var slotPool))
                    inventory.Mods[deviceId] = slotPool = new Dictionary<string, HashSet<MongoId>>();
                slotPool[BatteriesRechargedMod.BatterySlotName] = BotBatteriesFor(batteries).Select(id => new MongoId(id)).ToHashSet();
                added++;
            }

            if (bot!.BotChances is { } chances)
            {
                chances.EquipmentModsChances ??= new Dictionary<string, double>();
                chances.WeaponModsChances ??= new Dictionary<string, double>();
                chances.EquipmentModsChances[BatteriesRechargedMod.BatterySlotName] = config.BotDeviceBatteryChance; // NVGs, headsets
                chances.WeaponModsChances[BatteriesRechargedMod.BatterySlotName] = config.BotDeviceBatteryChance;    // lights, lasers, sights
            }

            if (added > 0) changedTypes++;
        }
        return changedTypes;
    }

    /// <summary>Bots use disposable batteries, unless a device only takes rechargeables (like 18650 lights).</summary>
    private static IEnumerable<string> BotBatteriesFor(string[] fits)
    {
        var rechargeable = BatteryDefinitions.NewBatteries.Where(b => b.Rechargeable).Select(b => b.Id).ToHashSet();
        var disposable = fits.Where(id => !rechargeable.Contains(id)).ToArray();
        return disposable.Length > 0 ? disposable : fits;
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
    private static readonly HashSet<string> Roles =
        new(["assault", "assaultGroup", "cursedAssault", "marksman", "pmcBEAR", "pmcUSEC", "pmcBot"], StringComparer.OrdinalIgnoreCase);

    internal static ModConfig Config = new();
    internal static BotGeneratorHelper? Helper;
    internal static Action<string>? Log; // only with debugLogging

    private static bool IsBoss(string role) =>
        role.StartsWith("boss", StringComparison.OrdinalIgnoreCase) || role.Equals("sectantPriest", StringComparison.OrdinalIgnoreCase);

    protected override MethodBase? GetTargetMethod() =>
        AccessTools.Method(typeof(BotLootGenerator), nameof(BotLootGenerator.GenerateLoot));

    [PatchPostfix]
    public static void Postfix(MongoId botId, BotGenerationDetails botGenerationDetails, BotBaseInventory botInventory)
    {
        FillEmptyPacks(botGenerationDetails.RoleLowercase, botInventory);

        var role = botGenerationDetails.RoleLowercase;
        if (Helper is null || role is null) return;
        var boss = IsBoss(role);
        if (!boss && !Roles.Contains(role)) return;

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
            var definition = Pick(BatteryDefinitions.Packs, p => p.LootWeight);
            items = [new Item { Id = rootId, Template = definition.Id }];
            items.AddRange(LootAndTraders.PackContents(definition, rootId, randomIds: true)); // full
        }
        else
        {
            var loose = BatteryDefinitions.NewBatteries.Where(b => !boss || b.Rechargeable).Select(b => (b.Id, Weight: b.LootWeight))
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
