using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using UnityEngine;

namespace BatteriesRecharged.Client;

/// <summary>
/// The F12 debug option "Spawn bot with night vision": tick it in a raid and a bot spawns, wearing a helmet with night
/// vision that is switched on but has no battery. The bot appears about 12 m in front of you. It should flip the
/// goggles up 1-2 seconds later (BotDeadGoggles). The tick springs back to off by itself.
/// The bot's model does not change (only its inventory), so don't expect to see goggles on it. Look for the log line
/// "night vision ... is dead, flipped it up" (needs "Debug logging").
/// </summary>
internal static class DebugNvgBot
{
    private const string Helmet = "5a154d5cfcdbcb001a3b00da"; // Ops-Core FAST MT Super High Cut (has a night vision mount slot)
    private const string Mount = "5a16b93dfcdbcbcae6687261";  // AN/PVS-14 Norotos dual dovetail mount
    private const string Goggles = "57235b6f24597759bf5a30f1"; // L3Harris AN/PVS-14

    internal static ConfigEntry<bool> Entry;
    private static HashSet<Player> _before;
    private static float _giveUpAt;

    internal static void Bind(ConfigFile config)
    {
        Entry = config.Bind(
            "Debug",
            "Spawn bot with night vision",
            false,
            new ConfigDescription(
                "For testing only, in a raid: tick it once. A bot spawns in front of you wearing night vision that is on but has no battery. " +
                "It should flip the goggles up 1-2 seconds later (needs 'Bots flip up dead night vision'; turn on 'Debug logging' to see it in the log). It unticks itself.",
                null,
                new ConfigurationManagerAttributes { IsAdvanced = true }));
        Entry.SettingChanged += (_, __) =>
        {
            if (!Entry.Value) return;
            Entry.Value = false; // a button: back to off
            Spawn();
        };
    }

    private static void Spawn()
    {
        try
        {
            var world = Singleton<GameWorld>.Instance;
            var botGame = Singleton<IBotGame>.Instantiated ? Singleton<IBotGame>.Instance : null;
            var spawner = botGame?.BotsController?.BotSpawner;
            if (world == null || world.MainPlayer == null || spawner == null)
            {
                Plugin.Log.LogWarning("Spawn bot with night vision: only works in a raid.");
                return;
            }
            _before = new HashSet<Player>(world.AllAlivePlayersList);
            _giveUpAt = Time.time + 40f;
            var parameters = new BotSpawnParams { ShallBeGroup = new ShallBeGroupParams(false, false, 1) };
            _ = spawner.SpawnBotByTypeForce(1, WildSpawnType.assault, BotDifficulty.normal, parameters);
            Plugin.Log.LogInfo("Spawn bot with night vision: asked for a bot, waiting for it to appear (up to 40 s).");
        }
        catch (Exception e)
        {
            _before = null;
            Plugin.Log.LogError($"Spawn bot with night vision failed: {e}");
        }
    }

    /// <summary>Called every frame: when the new bot shows up, gives it the goggles and moves it next to you.</summary>
    internal static void Tick()
    {
        if (_before == null) return;
        if (Time.time > _giveUpAt)
        {
            Plugin.Log.LogWarning("Spawn bot with night vision: no new bot appeared in 40 s (the spawner may have refused: too many bots?).");
            _before = null;
            return;
        }
        var world = Singleton<GameWorld>.Instance;
        if (world == null) { _before = null; return; }

        var fresh = world.AllAlivePlayersList.FirstOrDefault(p => p != null && p.IsAI && !_before.Contains(p) && p.AIData?.BotOwner != null);
        if (fresh == null) return;
        _before = null;
        try { Equip(world.MainPlayer, fresh); }
        catch (Exception e) { Plugin.Log.LogError($"Spawn bot with night vision: equip failed: {e}"); }
    }

    private static void Equip(Player me, Player bot)
    {
        var factory = Singleton<ItemFactory>.Instance;
        var helmet = (CompoundItem)factory.CreateItem(NewId(), Helmet, null);
        var mount = (CompoundItem)factory.CreateItem(NewId(), Mount, null);
        var goggles = factory.CreateItem(NewId(), Goggles, null);

        Put(helmet, "mod_nvg", mount);
        Put(mount, "mod_nvg", goggles);

        var head = bot.Inventory.Equipment.GetSlot(EquipmentSlot.Headwear);
        if (head.ContainedItem != null) head.RemoveItemWithoutRestrictions();
        if (!head.AddWithoutRestrictions(helmet).Succeeded) throw new InvalidOperationException("the bot's head slot refused the helmet");

        var owner = bot.AIData.BotOwner;
        owner.NightVision.Activate(); // finds the goggles on the head, like at normal spawn
        var togglable = goggles.GetItemComponent<NightVisionComponent>().Togglable;
        _ = bot.InventoryController.TryRunNetworkTransaction(togglable.Set(value: true, simulate: true));
        owner.NightVision.UsingNow = true;

        var spot = me.Transform.position + me.Transform.forward * 12f;
        bot.Teleport(spot);
        Plugin.Log.LogInfo($"Spawn bot with night vision: {bot.Profile?.Nickname} now wears night vision with no battery, 12 m in front of you. It should flip it up in 1-2 s.");
    }

    private static void Put(CompoundItem parent, string slotId, Item child)
    {
        var slot = parent.Slots.FirstOrDefault(s => s.ID == slotId) ?? throw new InvalidOperationException($"{parent.LocalizedName()} has no {slotId} slot");
        if (!slot.AddWithoutRestrictions(child).Succeeded) throw new InvalidOperationException($"{slotId} refused {child.LocalizedName()}");
    }

    private static string NewId() => Guid.NewGuid().ToString("N").Substring(0, 24);
}
