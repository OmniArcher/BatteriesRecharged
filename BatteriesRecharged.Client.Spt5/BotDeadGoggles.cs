using System;
using System.Collections.Generic;
using System.Reflection;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using HarmonyLib;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace BatteriesRecharged.Client;

/// <summary>
/// Bots and night vision with no power (empty battery, or broken: Component Wear condition 0, for example after a hit
/// with Brutal Realistic). The game's bots never notice: they keep the goggles down and think they see in the dark.
///  - Tick: a bot whose goggles are down but dead notices after a short reaction time (1-2 s) and flips them up.
///  - BotNightVisionSwitchOnPatch: the bot's own night vision check (every 60 s) doesn't flip dead goggles down again.
/// Only where the bots are simulated (single player, Fika host). Works with and without SAIN and That's Lit.
/// </summary>
public static class BotDeadGoggles
{
    private const float CheckSeconds = 0.5f;

    private static readonly Dictionary<BotOwner, float> FlipAt = new Dictionary<BotOwner, float>();
    private static float _timer;

    /// <summary>The goggles can't run: no battery or an empty one, or broken. Goggles without a battery slot are never dead.</summary>
    internal static bool IsDead(Item goggles) => goggles != null && !Power.IsPowered(goggles);

    /// <summary>Called every frame by BatteryDrainer's host component; works every CheckSeconds.</summary>
    internal static void Tick(float deltaTime)
    {
        var world = Singleton<GameWorld>.Instance;
        if (world == null) { FlipAt.Clear(); return; }
        _timer += deltaTime;
        if (_timer < CheckSeconds) return;
        _timer = 0f;
        if (Plugin.BotFlipDeadNvg?.Value == false) return;

        var players = world.AllAlivePlayersList;
        for (var i = 0; i < players.Count; i++)
        {
            var bot = players[i]?.AIData?.BotOwner;
            if (bot == null || !players[i].IsAI) continue;
            var nightVision = bot.NightVision;
            var goggles = nightVision?.NightVisionItem;
            if (nightVision == null || !nightVision.UsingNow || goggles == null || !(IsDead(goggles.Item) || (ServerSettings.Get()?.AllowClientTestSettings == true && Plugin.TestBotNvgDead?.Value == true)))
            {
                FlipAt.Remove(bot);
                continue;
            }

            // A short reaction time, different for every bot: a bot whose goggles die in a fight needs a moment to notice.
            if (!FlipAt.TryGetValue(bot, out var at))
            {
                FlipAt[bot] = Time.time + UnityEngine.Random.Range(1f, 2f);
                continue;
            }
            if (Time.time < at) continue;
            FlipAt.Remove(bot);
            FlipUp(bot, nightVision, goggles);
        }
        if (FlipAt.Count > 32) FlipAt.Clear(); // bots that died while waiting; the next check fills it again
    }

    private static void FlipUp(BotOwner bot, BotNightVisionData nightVision, NightVisionComponent goggles)
    {
        try
        {
            nightVision.UsingNow = false;
            var toggle = goggles.Togglable;
            if (toggle != null && toggle.On)
                _ = bot.GetPlayer.InventoryController.TryRunNetworkTransaction(toggle.Set(value: false, simulate: true));
            Plugin.Verbose($"Bot {bot.name}: night vision {goggles.Item.ShortName.Localized()} is dead, flipped it up.");
        }
        catch (Exception e)
        {
            Plugin.Verbose($"Bot dead goggles: couldn't flip up: {e.Message}");
        }
    }
}

/// <summary>The bot's own check for darkness flips its goggles down. Dead goggles stay up.</summary>
public class BotNightVisionSwitchOnPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(BotNightVisionData), nameof(BotNightVisionData.ToggleOnIfNeed));

    [PatchPrefix]
    public static bool Prefix(BotNightVisionData __instance)
    {
        try
        {
            if (Plugin.BotFlipDeadNvg?.Value == false) return true;
            return !BotDeadGoggles.IsDead(__instance.NightVisionItem?.Item); // false = skip: the goggles stay as they are
        }
        catch
        {
            return true; // never break the bot's own logic
        }
    }
}
