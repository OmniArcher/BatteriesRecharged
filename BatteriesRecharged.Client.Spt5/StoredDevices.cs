using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Comfort.Common;
using EFT;
using EFT.Interactive;
using EFT.InventoryLogic;
using HarmonyLib;
using SPTushonka.Reflection.Patching;

namespace BatteriesRecharged.Client;

/// <summary>
/// Devices that nobody wears are switched off (5.0 only): in a backpack, rig, pocket, secure container, stash, hideout
/// or other container, and on a dead body. This includes devices on a stored weapon or helmet. They stay off until the
/// player switches them on again.
///
/// Left alone: worn gear, the three weapon slots (BatteryDrainer.WornSlots / WeaponSlots) and items on the ground
/// (DroppedLights).
///
/// No scans during a raid. A completed move switches a device off when it goes into, or comes out of, such a place.
/// "Out of" catches devices we have not seen before, for example a headset that goes from a crate straight to your head.
/// A death switches off that character's devices. The menu is checked once each time its inventory is loaded.
/// </summary>
internal static class StoredDevices
{
    private static readonly HashSet<string> ActiveSlots =
        new HashSet<string>(BatteryDrainer.WornSlots.Concat(BatteryDrainer.WeaponSlots).Select(s => s.ToString()));

    private static IntPtr _checkedMenu;

    /// <summary>Is this device put away, or on a dead body? (Not when another mod holds it, see ExtraActiveDevices.)</summary>
    internal static bool IsStored(Item device) => device != null && IsStoredAt(device.CurrentAddress) && !HeldByOtherMod(device);

    private static bool IsStoredAt(ItemAddress address)
    {
        Slot slot = null;
        Item top = null;
        for (var depth = 0; address != null && depth < 32; depth++)
        {
            var container = address.Container;
            if (container == null) return false;
            if (address.TryCast<OwnerItself>() != null)
            {
                var inventory = container.TryCast<InventoryController>() != null;
                var body = container.TryCast<CorpseItemController>() != null;
                if (top?.TryCast<InventoryEquipment>() == null)
                    return inventory && top != null && top.TryCast<Weapon>() == null && top.TryCast<Mod>() == null; // a hideout slot. Not: an item on the ground, a preset preview
                return body || slot == null || !ActiveSlots.Contains(slot.ID);
            }
            slot = container.TryCast<Slot>();
            if (slot == null) return true; // a grid: backpack, rig, pocket, stash, crate...
            top = container.ParentItem;
            address = top?.CurrentAddress;
        }
        return top?.TryCast<InventoryEquipment>() != null && slot != null && !ActiveSlots.Contains(slot.ID);
    }

    private static bool HeldByOtherMod(Item device)
    {
        var source = BatteriesRechargedApi.ExtraActiveDevices;
        var player = source == null ? null : Singleton<GameWorld>.Instance?.MainPlayer;
        if (player == null) return false;
        try { return source(player)?.Any(d => d != null && d.Id.ToString() == device.Id.ToString()) == true; }
        catch (Exception) { return false; } // the drain loop already logs this
    }

    /// <summary>A completed move of an item. The place is where it went to, or where it came from.</summary>
    internal static void Moved(Item item, ItemAddress place, bool added)
    {
        // Ammo and batteries move all the time and have no parts.
        if (item?.TryCast<CompoundItem>() == null || place == null) return;
        if (ServerSettings.Loaded == null) return;
        var devices = SwitchedOn(item);
        if (devices.Count == 0) return;

        var stored = IsStoredAt(place);
        if (!stored)
        {
            // The place itself is fine, but the item can be a dropped bag with devices inside.
            devices = devices.Where(d => d.Id.ToString() != item.Id.ToString() && InsideGrid(d, item)).ToList();
            if (devices.Count == 0) return;
        }
        SwitchOff(devices, remember: true, added ? "put away" : "taken out of storage or off a body");
    }

    /// <summary>Is there a grid between the device and this item that holds it?</summary>
    private static bool InsideGrid(Item device, Item holder)
    {
        var at = device;
        for (var depth = 0; at != null && depth < 32; depth++)
        {
            if (at.Id.ToString() == holder.Id.ToString()) return false;
            var container = at.CurrentAddress?.Container;
            if (container == null) return false;
            if (container.TryCast<Slot>() == null) return true;
            at = container.ParentItem;
        }
        return false;
    }

    /// <summary>A player or bot died. For others only the lights change here: their other devices count as off on a body.</summary>
    internal static void Died(Player player)
    {
        if (ServerSettings.Loaded == null) return;
        var equipment = player?.Inventory?.Equipment;
        if (equipment == null) return;
        SwitchOff(SwitchedOn(equipment), remember: player.IsYourPlayer, "on a dead body");
    }

    /// <summary>In the menu, once each time the game loads your inventory (start, after a raid).</summary>
    internal static void CheckMenu()
    {
        var menu = Multimeter.MenuController;
        if (menu == null || menu.Pointer == _checkedMenu || ServerSettings.Loaded == null) return;
        var inventory = menu.Inventory;
        if (inventory?.Equipment == null || inventory.Stash == null) return;
        _checkedMenu = menu.Pointer;
        var devices = SwitchedOn(inventory.Equipment).Concat(SwitchedOn(inventory.Stash)).Where(IsStored).ToList();
        SwitchOff(devices, remember: true, "in the stash or a bag");
    }

    /// <summary>The powered devices in this item (and the item itself) with their switch on.</summary>
    private static List<Item> SwitchedOn(Item root)
    {
        var found = new List<Item>();
        foreach (var item in root.GetAllItems())
        {
            if (item?.TryCast<CompoundItem>() == null || Power.BatterySlot(item) == null) continue;
            var light = item.GetItemComponent<LightComponent>();
            if (PowerSwitch.HasSwitch(item) ? PowerSwitch.IsOn(item) : light != null && light.IsActive) found.Add(item);
        }
        return found;
    }

    private static void SwitchOff(List<Item> devices, bool remember, string where)
    {
        if (devices.Count == 0) return;
        var lights = new List<LightComponent>();
        var others = new List<Item>();
        foreach (var device in devices)
        {
            if (PowerSwitch.HasSwitch(device)) others.Add(device);
            else lights.Add(device.GetItemComponent<LightComponent>());
        }

        if (lights.Count > 0) Patches.LightToggle.SwitchOff(lights);
        if (remember && others.Count > 0) PowerSwitch.SwitchOff(others);
        if (lights.Count == 0 && !remember) return;

        FirstRun.Log($"device switched off: {where}.");
        Plugin.Verbose($"Switched off, {where}: {string.Join(", ", (remember ? devices : lights.Select(l => l.Item)).Select(d => d.ShortName.Localized()))}.");
    }
}

/// <summary>An item arrived somewhere.</summary>
public class DeviceStoredPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.DeclaredMethod(typeof(ItemController), nameof(ItemController.RaiseAddEvent));

    [PatchPostfix]
    public static void Postfix(AddItemEventArgs args)
    {
        try
        {
            if (args != null && args.Status == CommandStatus.Succeed) StoredDevices.Moved(args.Item, args.To, added: true);
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"Stored device check failed: {e}");
        }
    }
}

/// <summary>An item left somewhere.</summary>
public class DeviceTakenPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.DeclaredMethod(typeof(ItemController), nameof(ItemController.RaiseRemoveEvent));

    [PatchPostfix]
    public static void Postfix(RemoveItemEventArgs args)
    {
        try
        {
            if (args != null && args.Status == CommandStatus.Succeed) StoredDevices.Moved(args.Item, args.From, added: false);
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"Taken device check failed: {e}");
        }
    }
}

/// <summary>A player or bot died.</summary>
public class DeviceOwnerDiedPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.DeclaredMethod(typeof(Player), nameof(Player.OnDead));

    [PatchPostfix]
    public static void Postfix(Player __instance)
    {
        try { StoredDevices.Died(__instance); }
        catch (Exception e) { Plugin.Log.LogError($"Dead body device check failed: {e}"); }
    }
}
