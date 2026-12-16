using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Comfort.Common;
using EFT;
using EFT.Communications;
using EFT.InventoryLogic;
using EFT.UI;
using EFT.UI.Screens;
using HarmonyLib;
using SPT.Reflection.Patching;
using UnityEngine;
using Grid = EFT.InventoryLogic.Grid;

namespace BatteriesRecharged.Client;

/// <summary>
/// A key (F12 menu) that changes the battery of a device you use, with a spare from your rig or pockets.
///
///  - Which device: worn gear and the weapon in your hands, not those you switched off. No power first, then the lowest charge.
///  - Which spare: the fullest one that fits and has more charge than the battery in the device.
///  - It takes a few seconds. Your hands are in the game's own "inventory open" state meanwhile: the weapon is down, and
///    you can't shoot or aim. It stops if you open the inventory or change what's in your hands.
///  - The old battery goes where the spare was.
/// The items are moved with the game's normal operations, like dragging them yourself.
/// </summary>
public class QuickBatteryChange : MonoBehaviour
{
    private const float BaseSeconds = 3f;

    // Skills make it faster. At elite level (51) Troubleshooting takes 25% off, Intellect 10% off: 1.95 s with both.
    // Troubleshooting: quick work with your hands on your gear. Intellect: knowing your equipment.
    private const float TroubleShootingBonus = 0.25f, IntellectBonus = 0.10f;
    private const float EliteLevel = 51f;

    private const float OldOutAt = 0.13f, SpareTakenAt = 0.5f; // when the sounds play, as a part of the whole time

    private static readonly EquipmentSlot[] WornSlots =
    {
        EquipmentSlot.Headwear, EquipmentSlot.Earpiece, EquipmentSlot.FaceCover, EquipmentSlot.Eyewear,
    };
    private static readonly EquipmentSlot[] SpareSlots = { EquipmentSlot.TacticalVest, EquipmentSlot.Pockets };

    /// <summary>True while you're changing a battery.</summary>
    public static bool Busy { get; private set; }

    private void Update()
    {
        if (Busy || !KeyPressed()) return;
        try
        {
            var world = Singleton<GameWorld>.Instance;
            var player = world?.MainPlayer;
            if (player == null || world is HideoutGameWorld || !player.HealthController.IsAlive) return;
            if (player.IsInventoryOpened || !EftScreenManager.Instance.CheckCurrentScreen(EEftScreenType.BattleUI)) return;

            if (!Choose(player, out var device, out var spare, out var problem))
            {
                NotificationManager.DisplayWarningNotification(problem);
                return;
            }
            StartCoroutine(Change(player, device, spare));
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"Quick battery change failed: {e}");
        }
    }

    /// <summary>BepInEx's own IsDown() doesn't count while you hold any other key, such as W.</summary>
    private static bool KeyPressed()
    {
        var key = Plugin.QuickChangeKey.Value;
        return key.MainKey != KeyCode.None && Input.GetKeyDown(key.MainKey) && key.Modifiers.All(Input.GetKey);
    }

    private static bool Choose(Player player, out Item device, out Item spare, out string problem)
    {
        device = null;
        spare = null;
        var devices = WornSlots.Select(s => player.Equipment.GetSlot(s).ContainedItem).Where(i => i != null).SelectMany(i => i.GetAllItems()).ToList();
        if (player.HandsController?.Item is Weapon weapon) devices.AddRange(weapon.GetAllItems());
        devices = devices.Where(d => Power.BatterySlot(d) != null && !Power.IsWireless(d) && PowerSwitch.IsOn(d)) // not those you switched off
            .OrderBy(BatteriesRechargedApi.GetBatteryPercent).ToList(); // no power first (LINQ keeps the order of equals)
        if (devices.Count == 0)
        {
            problem = "No device that uses batteries";
            return false;
        }

        var spares = Spares(player);
        foreach (var d in devices)
        {
            var slot = Power.WeakestSlot(d); // several cells: change the weakest one
            var now = Percent(slot.ContainedItem);
            var best = spares.Where(s => slot.CheckCompatibility(s) && Percent(s) > now + 1f).OrderByDescending(Percent).FirstOrDefault();
            if (best == null) continue;
            device = d;
            spare = best;
            problem = null;
            return true;
        }
        problem = $"{devices[0].ShortName.Localized()}: no better battery in your rig or pockets";
        return false;
    }

    /// <summary>Loose batteries in your rig and pockets (not those inside devices or sealed packs).</summary>
    private static List<Item> Spares(Player player) =>
        SpareSlots.Select(s => player.Equipment.GetSlot(s).ContainedItem).Where(i => i != null).SelectMany(i => i.GetAllItems())
            .Where(i => i.CurrentAddress?.Container is Grid grid && !Patches.BatteryPacks.IsPack(grid.ParentItem) && Percent(i) > 0f)
            .ToList();

    private static float Percent(Item battery)
    {
        var charge = battery?.GetItemComponent<ResourceComponent>();
        return charge == null || charge.MaxResource <= 0f ? 0f : charge.Value / charge.MaxResource * 100f;
    }

    private IEnumerator Change(Player player, Item device, Item spare)
    {
        Busy = true;
        var hands = player.HandsController;
        var opened = false;
        try
        {
            if (hands is Player.FirearmController firearm)
            {
                firearm.SetTriggerPressed(false);
                firearm.SetAim(false);
            }
            player.SetInventoryOpened(true);
            opened = true; // no countdown panel on the HUD: the lowered weapon shows that you're busy

            // Sounds instead of a HUD message: take the old battery out, take the spare from the rig, click it in.
            var old = Power.WeakestSlot(device)?.ContainedItem;
            var oldOutPlayed = false;
            var spareTakenPlayed = false;
            var seconds = Duration(player);
            for (var elapsed = 0f; elapsed < seconds; elapsed += Time.deltaTime)
            {
                if (!StillPossible(player, hands)) yield break;
                if (!oldOutPlayed && elapsed >= OldOutAt * seconds)
                {
                    oldOutPlayed = true;
                    if (old != null) PlayItemSound(old, EInventorySoundType.pickup);
                }
                if (!spareTakenPlayed && elapsed >= SpareTakenAt * seconds)
                {
                    spareTakenPlayed = true;
                    PlayItemSound(spare, EInventorySoundType.pickup);
                }
                yield return null;
            }

            Task<IResult> task = null;
            try
            {
                task = Install(player, device, spare);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Quick battery change failed: {e}");
            }
            for (var wait = 0f; task != null && !task.IsCompleted && wait < 5f; wait += Time.deltaTime) yield return null;

            var done = task != null && task.Status == TaskStatus.RanToCompletion && task.Result.Succeed;
            if (done)
            {
                device.RaiseRefreshEvent();
                PlayUISound(EUISoundType.MenuInstallModFunc); // the "click" of a part going in, no HUD message
            }
            else
            {
                var reason = task == null ? "error" : task.IsFaulted ? task.Exception?.InnerException?.Message : task.IsCompleted ? task.Result.Error : "no answer";
                NotificationManager.DisplayWarningNotification($"{device.ShortName.Localized()}: couldn't change the battery");
                Plugin.Log.LogWarning($"Quick battery change of {device.ShortName.Localized()} failed: {reason}");
            }
        }
        finally
        {
            Busy = false;
            // If the real inventory is open now, the game closes this state itself.
            // (M&IT's own inventory is not the game's Inventory screen: it closes the state itself too, see MitCompat.)
            if (opened && player != null && !EftScreenManager.Instance.CheckCurrentScreen(EEftScreenType.Inventory) && !MitCompat.InventoryOpen)
                player.SetInventoryOpened(false);
        }
    }

    /// <summary>How long the change takes for this player: 3 s, less with Troubleshooting and Intellect.</summary>
    private static float Duration(Player player)
    {
        float Part(ESkillId id)
        {
            try
            {
                var level = player.Skills?.GetSkill(id)?.Level ?? 0;
                return Mathf.Clamp01(level / EliteLevel);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Quick battery change: couldn't read skill {id}: {e.Message}");
                return 0f;
            }
        }

        var troubleShooting = Part(ESkillId.TroubleShooting);
        var intellect = Part(ESkillId.Intellect);
        var seconds = BaseSeconds * (1f - TroubleShootingBonus * troubleShooting - IntellectBonus * intellect);
        Plugin.Verbose($"Quick battery change: {seconds:0.00} s (Troubleshooting {troubleShooting * EliteLevel:0}, Intellect {intellect * EliteLevel:0}).");
        return seconds;
    }

    /// <summary>An item's own inventory sound (like dragging it), heard only by you. Never stops the change.</summary>
    private static void PlayItemSound(Item item, EInventorySoundType type)
    {
        try
        {
            var group = string.IsNullOrEmpty(item.ItemSound) ? "generic" : item.ItemSound;
            Singleton<GUISounds>.Instance?.PlayItemSound(group, type);
        }
        catch (Exception e)
        {
            Plugin.Log.LogWarning($"Quick battery change sound failed: {e.Message}");
        }
    }

    private static void PlayUISound(EUISoundType type)
    {
        try
        {
            Singleton<GUISounds>.Instance?.PlayUISound(type);
        }
        catch (Exception e)
        {
            Plugin.Log.LogWarning($"Quick battery change sound failed: {e.Message}");
        }
    }

    private static bool StillPossible(Player player, object hands) =>
        player != null && player.HealthController.IsAlive && ReferenceEquals(player.HandsController, hands) && player.IsInventoryOpened &&
        EftScreenManager.Instance.CheckCurrentScreen(EEftScreenType.BattleUI) && !MitCompat.InventoryOpen; // M&IT's Tab inventory: stop, like the game's

    /// <summary>Puts the spare in the device, and the old battery where the spare was (or anywhere on you if it doesn't fit there).</summary>
    private static async Task<IResult> Install(Player player, Item device, Item spare)
    {
        var controller = player.InventoryController;
        var slot = Power.WeakestSlot(device);
        if (slot == null || !(spare.CurrentAddress?.Container is Grid)) return new FailedResult("the battery or the device has moved");

        var target = slot.CreateItemAddress();
        var old = slot.ContainedItem;
        if (old == null) return await controller.TryRunNetworkTransaction(ItemManipulator.Move(spare, target, controller, simulate: true));

        var swap = ItemManipulator.Swap(spare, target, old, spare.CurrentAddress, controller, simulate: true);
        if (swap.Succeeded) return await controller.TryRunNetworkTransaction(swap);

        var space = controller.FindGridToPickUp(old);
        if (space == null) return new FailedResult("no space for the old battery");
        var moved = await controller.TryRunNetworkTransaction(ItemManipulator.Move(old, space, controller, simulate: true));
        if (moved.Failed) return moved;
        return await controller.TryRunNetworkTransaction(ItemManipulator.Move(spare, target, controller, simulate: true));
    }
}

/// <summary>
/// No shooting or aiming while you change a battery. Several controller classes have their own version of these methods,
/// so we patch each one (as WeaponLightsPowerPatch does).
/// </summary>
public class HandsBusyPatch : ModulePatch
{
    private readonly MethodBase _target;

    private HandsBusyPatch(MethodBase target) : base($"BatteriesRecharged_HandsBusy_{target.DeclaringType?.FullName}_{target.Name}")
    {
        _target = target;
    }

    protected override MethodBase GetTargetMethod() => _target;

    public static void PatchAll()
    {
        var baseType = typeof(Player.FirearmController);
        foreach (var type in AccessTools.AllTypes().Where(t => baseType.IsAssignableFrom(t)))
        {
            foreach (var name in new[] { nameof(Player.FirearmController.SetTriggerPressed), nameof(Player.FirearmController.SetAim) })
            {
                var method = type.GetMethod(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly, null, new[] { typeof(bool) }, null);
                if (method != null && !method.IsAbstract) new HandsBusyPatch(method).Enable();
            }
        }
    }

    [PatchPrefix]
    public static void Prefix(Player.FirearmController __instance, ref bool __0)
    {
        if (!QuickBatteryChange.Busy || !__0) return;
        var mine = Singleton<GameWorld>.Instance?.MainPlayer?.HandsController;
        if (ReferenceEquals(__instance, mine)) __0 = false;
    }
}
