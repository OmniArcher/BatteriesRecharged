using System.Reflection;
using HarmonyLib;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.Controllers;
using SPTarkov.Server.Core.Extensions;
using SPTarkov.Server.Core.Generators.Loot;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.Hideout;
using SPTarkov.Server.Core.Models.Eft.Inventory;
using SPTarkov.Server.Core.Models.Eft.ItemEvent;

namespace BatteriesRecharged.Server;

/// <summary>
/// Wireless devices (earbuds, TEP-300, thermal scopes and cameras) hold a sealed rechargeable cell instead of battery slots.
/// The cell is a child item of the device in the locked slot "mod_battery". This class makes sure every wireless device
/// always has one: on loot, on bots, on purchases, and in profiles (old saves, items found in raid).
/// </summary>
public static class WirelessCells
{
    /// <summary>Item IDs of the wireless devices. Filled by DeviceSlotPass.</summary>
    public static readonly HashSet<string> Devices = [];

    public static Action<string> Log = _ => { };

    public static Item NewCell(string deviceId, double percent) =>
        NewCell(deviceId, new UpdResource { Value = Math.Round(percent), UnitsConsumed = 0 });

    public static Item NewCell(string deviceId, UpdResource charge) => new()
    {
        Id = new MongoId(),
        Template = ItemIds.SealedCell,
        ParentId = deviceId,
        SlotId = BatteriesRechargedMod.BatterySlotName,
        Upd = new Upd { Resource = charge },
    };

    /// <summary>A cell found or looted starts between 30 and 100 percent.</summary>
    public static double RollStart() => 30 + Random.Shared.NextDouble() * 70;

    public static bool IsDevice(Item item) => Devices.Contains(item.Template.ToString());

    /// <summary>
    /// Profile pass: removes sealed cells that lost their device, and gives every wireless device without a cell one.
    /// Returns what it did, or null if nothing changed.
    /// </summary>
    public static string? FillProfile(PmcData pmc)
    {
        var items = pmc.Inventory?.Items;
        if (items is null || Devices.Count == 0) return null;

        var ids = items.Select(i => i.Id.ToString()).ToHashSet();
        var orphans = items.RemoveAll(i => i.Template.ToString() == ItemIds.SealedCell && (i.ParentId is null || !ids.Contains(i.ParentId)));
        var withCell = items.Where(i => i.Template.ToString() == ItemIds.SealedCell && i.ParentId != null)
            .Select(i => i.ParentId!).ToHashSet();
        var added = items.Where(i => IsDevice(i) && !withCell.Contains(i.Id.ToString()))
            .Select(d => NewCell(d.Id.ToString(), RollStart())).ToList();
        items.AddRange(added);

        if (orphans == 0 && added.Count == 0) return null;
        return $"{added.Count} sealed cells added, {orphans} orphan cells removed";
    }
}

/// <summary>A wireless device that enters the stash (trader, flea market, mail, quest reward) gets a full sealed cell.</summary>
public class WirelessStashPatch : AbstractPatch
{
    protected override MethodBase? GetTargetMethod() =>
        AccessTools.Method(typeof(InventoryHelper), nameof(InventoryHelper.AddItemToStash));

    [PatchPrefix]
    public static void Prefix(AddItemDirectRequest request)
    {
        var list = request?.ItemWithModsToAdd;
        if (list is null || list.Count == 0) return;
        var add = list.Where(d => WirelessCells.IsDevice(d) &&
                                  !list.Any(c => c.ParentId == d.Id.ToString() && c.SlotId == BatteriesRechargedMod.BatterySlotName))
            .Select(d => WirelessCells.NewCell(d.Id.ToString(), 100)).ToList();
        if (add.Count > 0) list.AddRange(add);
    }
}

/// <summary>Map loot (containers and floor) with a wireless device gets its sealed cell, charged 30-100 percent.</summary>
public class WirelessLootPatch : AbstractPatch
{
    protected override MethodBase? GetTargetMethod() =>
        AccessTools.Method(typeof(LocationLootGenerator), nameof(LocationLootGenerator.GenerateLocationLoot));

    [PatchPostfix]
    public static void Postfix(List<SpawnpointTemplate> __result)
    {
        if (WirelessCells.Devices.Count == 0) return;
        var total = 0;
        foreach (var spawn in __result)
        {
            var list = spawn.Items?.ToList();
            if (list is null) continue;
            var devices = list.Where(i => WirelessCells.Devices.Contains(i.Template.ToString())).ToList();
            var changed = false;
            foreach (var device in devices)
            {
                var id = device.Id.ToString();
                if (list.Any(c => c.ParentId == id && c.SlotId == BatteriesRechargedMod.BatterySlotName)) continue;
                list.Add(WirelessCells.NewCell(id, WirelessCells.RollStart()).ToLootItem());
                changed = true;
                total++;
            }
            if (changed) spawn.Items = list;
        }
        if (total > 0) WirelessCells.Log($"Loot: {total} wireless devices got a sealed cell.");
    }
}

/// <summary>
/// The two special bays of the Charging Station: slots 6 and 7 of the station in the profile (after the six plain
/// battery bays). Slot 6 ("Wireless charger") takes any wireless device; slot 7 ("USB charger") takes the multimeter.
/// A bay holds a whole item (and its children, for a device's sealed cell). The profile keeps them as a flat list;
/// a child lists its parent ("parentId", "slotId") so the game can rebuild it with its cell in it.
/// </summary>
public static class WirelessBays
{
    public const int Count = 2;
    public const int MinLevel = 2;
    public static int First => ChargingStationArea.MaxSlots;
    public static int UsbIndex => First + 1;

    public static SPTarkov.Server.Core.Routers.EventOutputHolder? Output;
    public static InventoryHelper? Inventory;
    public static Action<string> Log = _ => { };

    public static bool IsWirelessSlot(int index) => index >= First && index < First + Count;

    /// <summary>Is this item allowed in this bay? Slot 6: any wireless device. Slot 7: the multimeter.</summary>
    public static bool IsAllowed(int index, Item item) =>
        index == UsbIndex ? item.Template.ToString() == ItemIds.Multimeter : WirelessCells.IsDevice(item);

    /// <summary>Puts a device or the multimeter from the stash into a special bay. Called instead of SPT's own code.</summary>
    public static ItemEventRouterResponse Put(PmcData pmc, HideoutPutItemInRequestData request, MongoId session)
    {
        var output = Output!.GetOutput(session);
        var area = ChargingStationArea.FindInProfile(pmc);
        if (area?.Slots is null || (area.Level ?? 0) < MinLevel || Inventory is null) return output;

        foreach (var (key, reference) in request.Items!)
        {
            var items = pmc.Inventory!.Items!;
            var root = items.FirstOrDefault(i => i.Id == reference.Id);
            if (root is null || !int.TryParse(key, out var index) || !IsWirelessSlot(index)) { Log($"Special bay: bad request (slot {key})."); continue; }
            var slot = area.Slots.FirstOrDefault(s => s.LocationIndex == index);
            if (slot is null || slot.Items is { Count: > 0 } || !IsAllowed(index, root)) { Log($"Special bay: slot {key} is taken or {root.Template} does not fit there."); continue; }

            var stored = new List<HideoutItem> { new() { Id = root.Id, Template = root.Template, Upd = root.Upd } };
            var queue = new Queue<string>([root.Id.ToString()]);
            while (queue.Count > 0)
            {
                var parent = queue.Dequeue();
                foreach (var child in items.Where(i => i.ParentId == parent))
                {
                    var h = new HideoutItem { Id = child.Id, Template = child.Template, Upd = child.Upd };
                    h.ExtensionData!["parentId"] = child.ParentId;
                    h.ExtensionData!["slotId"] = child.SlotId;
                    stored.Add(h);
                    queue.Enqueue(child.Id.ToString());
                }
            }
            slot.Items = stored;
            Inventory.RemoveItem(pmc, root.Id, session, output);
        }
        return output;
    }

    /// <summary>Gives the device in a wireless bay (with its cell) back to the stash. Returns false if the slot is not ours.</summary>
    public static bool TakeOut(PmcData pmc, HideoutTakeItemOutRequestData request, MongoId session, ref ItemEventRouterResponse result)
    {
        var index = request.Slots?.FirstOrDefault();
        if (index is not { } i || !IsWirelessSlot(i) || Inventory is null) return false;

        var output = Output!.GetOutput(session);
        result = output;
        var slot = ChargingStationArea.FindInProfile(pmc)?.Slots?.FirstOrDefault(s => s.LocationIndex == i);
        if (slot?.Items is not { Count: > 0 } stored) { Log($"Wireless bay: nothing in slot {i}."); return true; }

        var list = new List<Item>();
        foreach (var h in stored)
        {
            var item = h.ConvertToItem();
            if (list.Count > 0)
            {
                item.ParentId = h.ExtensionData?.GetValueOrDefault("parentId")?.ToString();
                item.SlotId = h.ExtensionData?.GetValueOrDefault("slotId")?.ToString();
            }
            list.Add(item);
        }
        list[0].Upd ??= new Upd { StackObjectsCount = 1 };

        Inventory.AddItemToStash(session, new AddItemDirectRequest
        {
            ItemWithModsToAdd = list,
            FoundInRaid = list[0].Upd?.SpawnedInSession,
            Callback = null,
            UseSortingTable = false,
        }, pmc, output);

        if (output.Warnings is not { Count: > 0 }) slot.Items = null;
        return true;
    }
}

/// <summary>Replaces SPT's "put items in area slots" for the Charging Station's wireless bays (SPT would drop the cell).</summary>
public class WirelessBayPutPatch : AbstractPatch
{
    protected override MethodBase? GetTargetMethod() =>
        AccessTools.Method(typeof(HideoutController), nameof(HideoutController.PutItemsInAreaSlots));

    // Arguments are read by type, so a renamed parameter (SPT 4.0 and 4.1) does not matter.
    [PatchPrefix]
    public static bool Prefix(object[] __args, ref ItemEventRouterResponse __result)
    {
        var request = __args.OfType<HideoutPutItemInRequestData>().FirstOrDefault();
        var pmc = __args.OfType<PmcData>().FirstOrDefault();
        if (request is null || pmc is null || request.AreaType != ChargingStationArea.AreaType) return true;
        BatteryCharger.Settle(__args.OfType<MongoId>().First());
        if (!request.Items!.Keys.Any(k => int.TryParse(k, out var i) && WirelessBays.IsWirelessSlot(i))) return true;

        try { __result = WirelessBays.Put(pmc, request, __args.OfType<MongoId>().First()); }
        catch (Exception e) { WirelessBays.Log($"Wireless bay put failed: {e.Message}"); return true; }
        return false;
    }
}
