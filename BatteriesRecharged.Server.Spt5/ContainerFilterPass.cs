using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Spt.Tables;
#if SPT40
using SPTarkov.Server.Core.Services;
#endif

namespace BatteriesRecharged.Server;

/// <summary>
/// Lets our batteries and packs go into every container that takes batteries, from the game or from other mods.
/// A pack is a small container, so a grid that only allows batteries or barter items refuses it. A grid that lists
/// the vanilla AA or D battery by ID also refuses our loose cells. It runs late, like <see cref="DeviceSlotPass"/>,
/// so that containers from other mods are in the database. Excluded lists are not changed.
/// </summary>
[Injectable(TypePriority = OnLoadOrder.SaveCallbacks - 100)]
#if SPT40
public class ContainerFilterPass(ISptLogger<ContainerFilterPass> logger, DatabaseService database) : IOnLoad
{
    private TemplateTable templates => database.GetTemplates();

    public Task OnLoad() => OnLoadAsync(CancellationToken.None);
#else
public class ContainerFilterPass(ISptLogger<ContainerFilterPass> logger, TemplateTable templates) : IOnLoad
{
#endif
    private const string Tag = "[BatteriesRecharged]";
    private const string BarterItemCategory = "5448eb774bdc2d0a728b4567";

    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        // A grid takes batteries when its filter names one of these.
        MongoId[] vanilla = [.. BatteryDefinitions.VanillaBatteries.Select(id => new MongoId(id))];
        MongoId[] markers = [.. vanilla, new MongoId(ItemIds.BatteryCategory), new MongoId(BarterItemCategory)];

        var packs = BatteryDefinitions.Packs.Select(p => p.Id).ToHashSet();
        // Each of our items, with its own ID and the IDs of all its categories: a filter that names any of them accepts it.
        var ours = BatteryDefinitions.NewBatteries.Select(b => b.Id).Concat(packs)
            .Select(id => (Id: new MongoId(id), Chain: Chain(new MongoId(id))))
            .Where(o => o.Chain.Count > 0) // an item that failed to be created
            .ToList();

        var changed = new List<string>();
        foreach (var (id, item) in templates.Items.ToList())
        {
            if (packs.Contains(id.ToString())) continue; // a pack only holds its own battery
            var added = false;
            foreach (var grid in item.Properties?.Grids ?? [])
            foreach (var filter in grid.Properties?.Filters ?? [])
            {
                if (filter.Filter is not { } allowed || !markers.Any(allowed.Contains)) continue;
                var excluded = filter.ExcludedFilter;
                if (excluded is not null && vanilla.All(v => Chain(v).Any(excluded.Contains))) continue; // no batteries here
                var missing = ours
                    .Where(o => !o.Chain.Any(allowed.Contains) && excluded?.Any(o.Chain.Contains) != true)
                    .ToList();
                foreach (var o in missing) allowed.Add(o.Id);
                added |= missing.Count > 0;
            }
            if (added) changed.Add($"{item.Name} ({id})");
        }

        // The multimeter goes into the special slots (pockets with special slots, from the game or from other mods).
        var meter = new MongoId(ItemIds.Multimeter);
        var specialSlots = 0;
        foreach (var (_, item) in templates.Items)
        foreach (var slot in item.Properties?.Slots ?? [])
        {
            if (slot.Name?.StartsWith("SpecialSlot") != true) continue;
            foreach (var filter in slot.Properties?.Filters ?? [])
                if (filter.Filter is { } allowed && allowed.Add(meter)) specialSlots++;
        }

        logger.Info($"{Tag} Container filters: our batteries and packs added to {changed.Count} containers; multimeter added to {specialSlots} special slots.");
        if (BatteriesRechargedMod.LoadedConfig.DebugLogging)
            foreach (var line in changed) logger.Info($"{Tag} Container changed: {line}");

        return Task.CompletedTask;
    }

    /// <summary>An item's ID followed by the IDs of its categories. Empty if the item doesn't exist.</summary>
    private List<MongoId> Chain(MongoId id)
    {
        var chain = new List<MongoId>();
        // depth limit guards against a broken tree from a bad mod
        while (chain.Count < 20 && templates.Items.TryGetValue(id, out var item))
        {
            chain.Add(id);
            id = item.Parent;
        }
        return chain;
    }
}
