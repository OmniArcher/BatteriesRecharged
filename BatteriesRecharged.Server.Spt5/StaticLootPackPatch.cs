using System.Reflection;
using HarmonyLib;
using SPTarkov.Server.Core.Extensions;
using SPTarkov.Server.Core.Generators.Loot;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Spt.Dialog;
using SPTarkov.Server.Core.Services.Commerce;
using SPTarkov.Reflection.Patching;

namespace BatteriesRecharged.Server;

/// <summary>
/// When SPT spawns an item in a loot container (crate, drawer, jacket...), it only fills in contents for
/// weapons, ammo boxes, magazines and armor. Everything else spawns empty, which would mean empty battery packs.
///
/// This patch runs right after SPT creates a container item ("Postfix"). If the item is one of our packs,
/// it puts the full set of batteries inside it.
/// </summary>
public class StaticLootPackPatch : AbstractPatch
{
    protected override MethodBase? GetTargetMethod() =>
        AccessTools.Method(typeof(LocationLootGenerator), "CreateStaticLootItem");

    [PatchPostfix]
    public static void Postfix(ref ContainerItem? __result) => FillPack(__result);

    /// <summary>
    /// If the item is one of our packs: removes whatever is inside it, then adds the full set of batteries.
    /// Removing first makes this safe to run twice, and corrects packs another mod has already filled.
    /// </summary>
    internal static void FillPack(ContainerItem? result)
    {
        var root = result?.Items?.FirstOrDefault();
        if (root is null) return;

        var pack = BatteryDefinitions.FindPack(root.Template);
        if (pack is null) return;

        // Packs hold only batteries, so the root's direct children are all there is to remove.
        var items = result!.Items!.Where(i => i.ParentId != root.Id.ToString()).ToList();
        // Random IDs here: every spawned pack must have unique child IDs.
        items.AddRange(LootAndTraders.PackContents(pack, root.Id, randomIds: true));
        result.Items = items;
    }
}

/// <summary>
/// Lots of Loot Redux (optional) replaces SPT's loot item creation with its own generator. That generator fills
/// every small container, our packs included, with 1 to "grid size" random items from the grid filter, so packs
/// came out part-filled. It also rebuilds floor loot through its own method, so StaticLootPackPatch never ran
/// there. This postfix on its method gives packs the full set wherever it creates them.
/// Found by name: without Lots of Loot, Target is null and the patch is never enabled.
/// </summary>
public class LotsOfLootPackPatch : AbstractPatch
{
    internal static readonly MethodInfo? Target =
        AccessTools.TypeByName("LotsofLoot.Generators.LotsofLootLocationLootGenerator") is { } type
            ? AccessTools.Method(type, "CreateStaticLootItem")
            : null;

    protected override MethodBase? GetTargetMethod() => Target;

    [PatchPostfix]
    public static void Postfix(ref ContainerItem? __result) => StaticLootPackPatch.FillPack(__result);
}

/// <summary>
/// Last check on all of a raid's map loot (containers and floor), after SPT or any other mod has built it: a pack
/// without its full set of batteries gets it. The patches above fill packs where we know they're made; an empty pack
/// still reached a player (tested 2026-12-04, Lots of Loot installed), so this also logs where each one came from.
/// </summary>
public class LootPackCheckPatch : AbstractPatch
{
    internal static Action<string>? Log;

    protected override MethodBase? GetTargetMethod() =>
        AccessTools.Method(typeof(LocationLootGenerator), nameof(LocationLootGenerator.GenerateLocationLoot));

    [PatchPostfix]
    public static void Postfix(List<SpawnpointTemplate> __result)
    {
        foreach (var spawn in __result)
        {
            var items = spawn.Items?.ToList();
            if (items is null) continue;
            var short_ = ShortPacks(items);
            if (short_.Count == 0) continue;
            foreach (var (root, pack, count) in short_)
            {
                items.RemoveAll(i => i.ParentId == root.Id.ToString());
                items.AddRange(LootAndTraders.PackContents(pack, root.Id, randomIds: true).Select(i => i.ToLootItem()));
                Log?.Invoke($"Filled a loot pack: '{pack.Name}' had {count} of {pack.Count} batteries " +
                            $"(spawn '{spawn.Id}', inside {(string.IsNullOrEmpty(root.ParentId) ? "nothing (floor)" : items.FirstOrDefault(i => i.Id.ToString() == root.ParentId)?.Template.ToString())}).");
            }
            spawn.Items = items;
        }
    }

    /// <summary>The packs in this list that don't hold their full count, with what they hold now.</summary>
    internal static List<(Item Root, PackDefinition Pack, int Count)> ShortPacks(IEnumerable<Item> items)
    {
        var list = items.ToList();
        var result = new List<(Item, PackDefinition, int)>();
        foreach (var item in list)
        {
            if (BatteryDefinitions.FindPack(item.Template) is not { } pack) continue;
            var count = list.Count(i => i.ParentId == item.Id.ToString());
            if (count != pack.Count) result.Add((item, pack, count));
        }
        return result;
    }
}

/// <summary>
/// Items sent by mail come without contents unless the sender adds them. That includes the SPT chat bot's
/// "spt give" command (which makes a bare item when the item has no preset), and any quest reward or message that
/// holds one of our packs. So packs arrived empty, and unpacking them gave nothing.
/// Every mailed item goes through MailSendService.SendMessageToPlayer: before it runs ("Prefix"), each of our packs
/// in the message that has nothing inside gets the full set of batteries.
/// </summary>
public class MailPackPatch : AbstractPatch
{
    protected override MethodBase? GetTargetMethod() =>
        AccessTools.Method(typeof(MailSendService), nameof(MailSendService.SendMessageToPlayer));

    [PatchPrefix]
    public static void Prefix(SendMessageDetails messageDetails)
    {
        var items = messageDetails?.Items;
        if (items is null || items.Count == 0) return;
        var added = new List<Item>();
        foreach (var item in items)
        {
            var pack = BatteryDefinitions.FindPack(item.Template);
            if (pack is null) continue;
            var id = item.Id.ToString();
            if (items.Any(i => i.ParentId == id)) continue; // already has its batteries
            added.AddRange(LootAndTraders.PackContents(pack, item.Id, randomIds: true));
        }
        items.AddRange(added);
    }
}
