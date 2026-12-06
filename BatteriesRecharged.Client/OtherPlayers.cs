using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using EFT;
using EFT.InventoryLogic;
using HarmonyLib;
using UnityEngine;

namespace BatteriesRecharged.Client;

/// <summary>
/// Fika: other players' lights and lasers dim and flicker on YOUR screen too.
///
/// Each player's own game drains their own gear, and the new charge is not sent over the network. So every game also
/// runs the drain for the other HUMAN players' lights and lasers, on its own copy of their items, with the same rates.
/// No network traffic is needed: whether a light is on is already synced by the game, and so is the battery that
/// was in it when the raid started or after a battery change.
///
///  - Only lights and lasers: they are the only powered devices whose effect other players can see. (Headset, NVG and
///    scope switches are not synced, and nobody else looks through them.)
///  - The simulated charge never goes below MinPercent. The owner's game decides when the battery is empty, and
///    switches the light off with the game's own network-synced call; until then it should still glow and flicker here.
///  - Bots are skipped: their drain is not simulated anywhere (see PLAN.md).
/// </summary>
public static class OtherPlayers
{
    /// <summary>Lowest simulated charge, in percent: the light still flickers until its owner switches it off.</summary>
    public const float MinPercent = 0.5f;

    private static readonly EquipmentSlot[] WornSlots =
    {
        EquipmentSlot.Headwear, EquipmentSlot.Earpiece, EquipmentSlot.FaceCover, EquipmentSlot.Eyewear,
    };
    private static readonly EquipmentSlot[] WeaponSlots =
    {
        EquipmentSlot.FirstPrimaryWeapon, EquipmentSlot.SecondPrimaryWeapon, EquipmentSlot.Holster,
    };
    private static readonly HashSet<string> LightCategories = new HashSet<string> { "Flashlight", "TacticalCombo", "LightLaser" };

    // Fika shows bots on clients as "observed" players with IsObservedAI = true (Player.IsAI is false for them there).
    // Read by name, so this mod still works without Fika.
    private static readonly Dictionary<Type, FieldInfo> ObservedAIFields = new Dictionary<Type, FieldInfo>();

    /// <summary>Is this player a bot, also when Fika shows it on a client?</summary>
    public static bool IsBot(Player player)
    {
        if (player.IsAI) return true;
        var type = player.GetType();
        if (!ObservedAIFields.TryGetValue(type, out var field))
            ObservedAIFields[type] = field = AccessTools.Field(type, "IsObservedAI");
        return field != null && field.GetValue(player) is bool ai && ai;
    }

    /// <summary>The other living human players in this raid (empty when you play alone).</summary>
    public static IEnumerable<Player> Humans(GameWorld world)
    {
        var me = world?.MainPlayer;
        if (world?.AllAlivePlayersList == null || me == null) return Enumerable.Empty<Player>();
        return world.AllAlivePlayersList.Where(p => p != null && p != me && p.HealthController.IsAlive && !IsBot(p));
    }

    /// <summary>Called once a second in raid: drains the switched-on lights of the other human players.</summary>
    public static void Tick(GameWorld world, ClientSettings settings, float seconds)
    {
        foreach (var player in Humans(world))
        {
            var equipment = player.Inventory?.Equipment;
            if (equipment == null) continue;
            var handsItem = player.HandsController?.Item;
            var inHands = handsItem != null ? new HashSet<Item>(handsItem.GetAllItems()) : new HashSet<Item>();

            foreach (var slotName in WornSlots.Concat(WeaponSlots))
            {
                var root = equipment.GetSlot(slotName)?.ContainedItem;
                if (root == null) continue;
                var onWeapon = WeaponSlots.Contains(slotName);
                foreach (var device in root.GetAllItems())
                {
                    if (!settings.Devices.TryGetValue(device.TemplateId.ToString(), out var info)) continue;
                    if (!LightCategories.Contains(info.Category)) continue;
                    var light = device.GetItemComponent<LightComponent>();
                    if (light == null || !light.IsActive || (onWeapon && !inHands.Contains(device))) continue;

                    var charge = Power.BatteryCharge(device);
                    if (charge == null || charge.MaxResource <= 0f) continue;
                    var floor = MinPercent / 100f * charge.MaxResource;
                    if (charge.Value <= floor) continue;
                    // The server's multiplier only: the F12 test multiplier is for your own gear.
                    var perSecond = 100f / (Mathf.Max(0.01f, info.Hours) * 3600f) * settings.DrainMultiplier;
                    charge.Value = Mathf.Max(floor, charge.Value - seconds * perSecond * charge.MaxResource / 100f);
                }
            }
        }
    }

    /// <summary>How bright another player's light looks: like yours, but never fully off while it's switched on.</summary>
    public static float Brightness(Item device)
    {
        var percent = BatteriesRechargedApi.GetBatteryPercent(device);
        if (percent < 0f) return 1f;
        var seed = BatteriesRechargedApi.Seed(device);
        var time = BatteriesRechargedApi.SharedTime;
        var battery = percent >= BatteriesRechargedApi.DimPercent
            ? 1f
            : BatteriesRechargedApi.GetBrightness(Mathf.Max(percent, MinPercent), seed, time);
        return Mathf.Min(battery, DeviceCondition.Contact(device, seed, time));
    }
}
