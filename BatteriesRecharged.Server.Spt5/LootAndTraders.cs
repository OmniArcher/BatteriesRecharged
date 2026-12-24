using System.Security.Cryptography;
using System.Text;
using SPTarkov.Server.Core.Extensions;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Spt.Tables;

namespace BatteriesRecharged.Server;

/// <summary>
/// Puts batteries and battery packs into trader stock and loot.
///
///  - Traders:    packs of disposable batteries, plus single rechargeable batteries
///  - Containers: single batteries AND packs
///  - Floor loot: packs only (vanilla floor AA / D batteries are turned into packs)
///  - Bots:       single batteries only
///
/// Loot rule: wherever a vanilla "anchor" battery (AA, or D for D packs) can spawn, our items can spawn too,
/// with weight = anchor's weight × the item's LootWeight × config lootMultiplier.
/// </summary>
public class LootAndTraders(TradersTable traders, LocationTable locations, ModConfig config, Action<string> log)
{
    private const string Roubles = "5449016a4bdc2d6f028b456f";
    private const string Dollars = "5696686a4bdc2da3298b456a";
    private const string Peacekeeper = "5935c25fb3acc3127c3d8cd9";

    // ------------------------------------------------------------------ traders

    /// <summary>Adds pack offers and single rechargeable offers. Returns how many offers were added.</summary>
    public int AddTraderOffers()
    {
        var added = 0;

        foreach (var battery in BatteryDefinitions.SpawnBatteries)
        foreach (var offer in battery.Offers)
            if (AddOffer(offer, battery.Id, pack: null)) added++;

        foreach (var pack in BatteryDefinitions.SpawnPacks)
        foreach (var offer in pack.Offers)
            if (AddOffer(offer, pack.Id, pack)) added++;

        foreach (var offer in BatteryDefinitions.MultimeterOffers)
            if (AddOffer(offer, ItemIds.Multimeter, pack: null)) added++;

        foreach (var offer in BatteryDefinitions.Tep300Offers)
            if (AddOffer(offer, ItemIds.PeltorTep300, pack: null)) added++;

        return added;
    }

    // 5.0: vanilla payment entries carry type "ItemRequirement"; without it the client shows no offer. 4.x leaves it unset.
#if SPT5
    private static BarterScheme Scheme(double count, string tpl) => new() { Type = "ItemRequirement", Count = count, Template = tpl };
#else
    private static BarterScheme Scheme(double count, string tpl) => new() { Count = count, Template = tpl };
#endif

    public bool AddOffer(TraderOffer offer, string itemTpl, PackDefinition? pack)
    {
        if (!traders.TryGetValue(offer.TraderId, out var trader) || trader.Assort is null) return false;

        // Each offer needs its own ID, stable across server starts. One item can have several offers at the same
        // trader (e.g. a barter at level 2 and a cash offer at level 4), so the level and kind are part of the ID.
        var offerId = StableId($"offer{offer.TraderId}{itemTpl}LL{offer.LoyaltyLevel}{(offer.IsBarter ? "barter" : "cash")}");
        if (trader.Assort.Items.Any(i => i.Id == offerId)) return false;

        trader.Assort.Items.Add(new Item
        {
            Id = offerId,
            Template = itemTpl,
            ParentId = "hideout",   // trader offers always use "hideout" as their parent
            SlotId = "hideout",
            // Limited by trader stock (refills on restock). Single items also get the per-player limit
            // ("X/Y left"). Packs don't: the client failed to show any price or barter for pack offers with a
            // per-player limit (tested 2026-12-01), while stock-limited packs worked.
#if SPT5
            // 5.0: vanilla offers are unlimited in stock and limited per player by BuyRestrictionMax (packs too).
            // A small real stock made the 5.0 client show "item has been sold".
            Upd = new Upd { UnlimitedCount = true, StackObjectsCount = 999999, BuyRestrictionMax = offer.Stock, BuyRestrictionCurrent = 0 },
#else
            Upd = pack is null
                ? new Upd { UnlimitedCount = false, StackObjectsCount = offer.Stock, BuyRestrictionMax = offer.Stock, BuyRestrictionCurrent = 0 }
                : new Upd { UnlimitedCount = false, StackObjectsCount = offer.Stock },
#endif
        });

        // A pack offer also lists the batteries inside it, so you buy a full pack.
        if (pack is not null)
            trader.Assort.Items.AddRange(PackContents(pack, offerId, withCount: true));

        // What you pay: a list of items. For cash it's one "item" (the currency); for a barter, the barter items.
        var payment = offer.IsBarter
            ? offer.Barter!.Select(b => Scheme(b.Count, b.ItemId)).ToList()
            : [Scheme(offer.Price, offer.TraderId == Peacekeeper ? Dollars : Roubles)];
        trader.Assort.BarterScheme[offerId] = [payment];
        trader.Assort.LoyalLevelItems[offerId] = offer.LoyaltyLevel;
        return true;
    }

    // ------------------------------------------------------------------ containers (static loot)

    /// <summary>Adds single batteries and packs to every container type that can hold the anchor battery.</summary>
    public void AddContainerLoot()
    {
        foreach (var (mapName, location) in locations.GetDictionary())
        {
            // Map loot is loaded lazily (only when a raid on that map needs it),
            // so we register a "transformer" that edits it at the moment it loads.
            location.StaticLoot?.AddTransformer(staticLoot =>
            {
                if (staticLoot is null) return staticLoot!;
                var containersChanged = 0;
                foreach (var container in staticLoot.Values)
                {
                    var list = container.ItemDistribution?.ToList();
                    if (list is null) continue;
                    var changed = false;

                    // Single batteries, anchored on AA.
                    if (WeightOf(list, ItemIds.AABattery) is { } aaWeight)
                        foreach (var battery in BatteryDefinitions.SpawnBatteries)
                            changed |= AddDistribution(list, battery.Id, aaWeight * battery.LootWeight);

                    // Packs (filled with batteries by StaticLootPackPatch when they spawn).
                    foreach (var pack in BatteryDefinitions.SpawnPacks)
                        if (WeightOf(list, pack.LootAnchor) is { } anchorWeight)
                            changed |= AddDistribution(list, pack.Id, anchorWeight * pack.LootWeight);

                    // The multimeter, where the Gas analyzer spawns (technical containers).
                    if (WeightOf(list, ItemIds.GasAnalyzer) is { } analyzerWeight)
                        changed |= AddDistribution(list, ItemIds.Multimeter, analyzerWeight * BatteryDefinitions.MultimeterLootWeight);

                    if (!changed) continue;
                    container.ItemDistribution = list;
                    containersChanged++;
                }
                if (config.DebugLogging) log($"Map '{mapName}' container loot loaded: batteries and packs added to {containersChanged} container types.");
                return staticLoot;
            });
        }
    }

    private static double? WeightOf(List<ItemDistribution> list, string tpl) =>
        list.FirstOrDefault(d => d.Tpl == tpl)?.RelativeProbability;

    private bool AddDistribution(List<ItemDistribution> list, string tpl, double rawWeight)
    {
        if (list.Any(d => d.Tpl == tpl)) return false;
        var weight = (float)Math.Max(1, Math.Round(rawWeight * config.LootMultiplier));
        list.Add(new ItemDistribution { Tpl = tpl, RelativeProbability = weight });
        return true;
    }

    // ------------------------------------------------------------------ floor (loose loot)

    /// <summary>
    /// Floor loot gets packs only:
    ///  - every vanilla AA / D lying on the floor becomes an AA / D pack (same spawn chance)
    ///  - CR123A, CR2032 and AAA packs are added wherever a floor AA could spawn
    /// </summary>
    public void AddFloorLoot()
    {
        var anchorToPack = BatteryDefinitions.Packs
            .Where(p => p.BatteryId == p.LootAnchor) // the AA pack (anchor AA) and D pack (anchor D)
            .ToDictionary(p => p.LootAnchor);
        var extraPacks = BatteryDefinitions.SpawnPacks.Where(p => !anchorToPack.ContainsValue(p)).ToList();

        foreach (var (mapName, location) in locations.GetDictionary())
        {
            location.LooseLoot?.AddTransformer(looseLoot =>
            {
                if (looseLoot?.Spawnpoints is null) return looseLoot!;
                var converted = 0;
                var added = 0;

                foreach (var spawn in looseLoot.Spawnpoints)
                {
                    var items = spawn.Template?.Items?.ToList();
                    var dist = spawn.ItemDistribution?.ToList();
                    if (items is null || dist is null) continue;

                    // Top-level single AA / D batteries (not ones already inside another item).
                    var singles = items.Where(i => string.IsNullOrEmpty(i.ParentId) && anchorToPack.ContainsKey(i.Template)).ToList();
                    if (singles.Count == 0) continue;
                    double? aaWeight = null;

                    foreach (var single in singles)
                    {
                        var pack = anchorToPack[single.Template];
                        var weight = dist.FirstOrDefault(d => d.ComposedKey?.Key == single.ComposedKey)?.RelativeProbability;
                        if (single.Template == ItemIds.AABattery) aaWeight ??= weight;

                        // Turn the single battery into a pack: same ID and same spawn key, so the spawn chance is unchanged.
                        single.Template = pack.Id;
                        single.Upd = null;
                        items.AddRange(PackContents(pack, single.Id).Select(i => i.ToLootItem()));
                        converted++;
                    }

                    // Extra packs where a floor AA could spawn.
                    if (aaWeight is { } w)
                        foreach (var pack in extraPacks)
                        {
                            var rootId = StableId(spawn.LocationId + pack.Id);
                            if (items.Any(i => i.Id == rootId)) continue;
                            var key = rootId.ToString(); // any unique text works as a spawn key
                            var root = new Item { Id = rootId, Template = pack.Id }.ToLootItem();
                            root.ComposedKey = key;
                            items.Add(root);
                            items.AddRange(PackContents(pack, rootId).Select(i => i.ToLootItem()));
                            dist.Add(new LooseLootItemDistribution
                            {
                                ComposedKey = new ComposedKey { Key = key },
                                RelativeProbability = Math.Max(1, Math.Round(w * pack.LootWeight * config.LootMultiplier)),
                            });
                            added++;
                        }

                    spawn.Template!.Items = items;
                    spawn.ItemDistribution = dist;
                }
                if (config.DebugLogging) log($"Map '{mapName}' floor loot loaded: {converted} AA/D spawns turned into packs, {added} extra pack spawns added.");
                return looseLoot;
            });
        }
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>
    /// The batteries inside a pack, laid out left-to-right, top-to-bottom in the pack's grid.
    /// </summary>
    public static List<Item> PackContents(PackDefinition pack, MongoId packItemId, bool randomIds = false, bool withCount = false)
    {
        var list = new List<Item>();
        for (var i = 0; i < pack.Count; i++)
            list.Add(new Item
            {
                Id = randomIds ? new MongoId() : StableId(packItemId.ToString() + i),
                Template = pack.BatteryId,
                ParentId = packItemId,
                SlotId = "main",
                Location = new ItemLocation { X = i % pack.GridW, Y = i / pack.GridW, R = ItemRotation.Horizontal },
                // Trader offers: vanilla child items carry a stack count; without it the 5.0 client may show "sold".
                Upd = withCount ? new Upd { StackObjectsCount = 1 } : null,
            });
        return list;
    }

    /// <summary>A valid 24-hex ID that's always the same for the same input.</summary>
    public static MongoId StableId(string seed)
    {
        var hash = MD5.HashData(Encoding.UTF8.GetBytes(seed));
        return new MongoId(Convert.ToHexString(hash, 0, 12).ToLowerInvariant());
    }
}
