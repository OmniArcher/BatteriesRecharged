using System;
using System.Collections.Generic;
using System.Reflection;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using HarmonyLib;
using SPT.Reflection.Patching;
using UnityEngine;

namespace BatteriesRecharged.Client;

/// <summary>
/// Bots and badly damaged weapon lights (Component Wear condition). A calm bot doesn't walk around with a flickering
/// light on. In a fight it may use it, and it flickers like any damaged light.
///
/// The game's bots, and SAIN, switch the weapon light only through BotLight.TurnOn / TurnOff, so this works with and
/// without SAIN and needs no reference to it. Only where the bots are simulated (single player, Fika host).
///  - BotDamagedLightOnPatch: a calm bot's TurnOn is skipped while its light is badly damaged.
///  - BotDamagedLights.Update: a calm bot with a badly damaged light that is on switches it off, after a short delay.
/// "Badly damaged" = damage severity of 0.5 or more: below half of "Damage effects start below" (25% by default).
/// </summary>
public static class BotDamagedLights
{
    public const float BadSeverity = 0.5f;
    private const float CheckSeconds = 2f;
    private const float LogEverySeconds = 60f;

    private static readonly AccessTools.FieldRef<BotLight, LightComponent> LightModRef =
        AccessTools.FieldRefAccess<BotLight, LightComponent>("_lightMod");

    private static readonly Dictionary<BotOwner, float> SwitchOffAt = new Dictionary<BotOwner, float>();
    private static readonly Dictionary<BotOwner, float> LastLogged = new Dictionary<BotOwner, float>();

    /// <summary>The bot's weapon light (what BotLight controls), or null.</summary>
    internal static LightComponent LightOf(BotOwner bot)
    {
        try { return bot?.BotLight == null ? null : LightModRef(bot.BotLight); }
        catch { return null; }
    }

    /// <summary>No target enemy, not shooting, not reloading.</summary>
    internal static bool IsCalm(BotOwner bot)
    {
        if (bot == null) return false;
        if (bot.Memory?.GoalEnemy != null) return false;
        if (bot.ShootData != null && bot.ShootData.Shooting) return false;
        if (bot.WeaponManager?.Reload != null && bot.WeaponManager.Reload.Reloading) return false;
        return true;
    }

    internal static bool IsBadlyDamaged(LightComponent light) =>
        light != null && (Plugin.TestBotLights?.Value == true || DeviceCondition.Severity(light.Item) >= BadSeverity);

    internal static void LogOnce(BotOwner bot, LightComponent light, string what)
    {
        if (!Plugin.VerboseLog.Value) return;
        if (LastLogged.TryGetValue(bot, out var last) && Time.time - last < LogEverySeconds) return;
        LastLogged[bot] = Time.time;
        Plugin.Verbose($"Bot {bot.name}: {what} (condition {DeviceCondition.Condition(light.Item):P0}).");
    }

    private static float _timer;

    /// <summary>Called every frame by BatteryDrainer's host component; works every CheckSeconds.</summary>
    internal static void Tick(float deltaTime)
    {
        var world = Singleton<GameWorld>.Instance;
        if (world == null) { SwitchOffAt.Clear(); LastLogged.Clear(); return; }
        _timer += deltaTime;
        if (_timer < CheckSeconds) return;
        _timer = 0f;
        if (Plugin.DamagedDevices?.Value == false) return;

        var players = world.AllAlivePlayersList;
        for (var i = 0; i < players.Count; i++)
        {
            var bot = players[i]?.AIData?.BotOwner;
            if (bot == null || !players[i].IsAI) continue;
            var light = LightOf(bot);
            if (light == null || !light.IsActive || !IsBadlyDamaged(light) || !IsCalm(bot))
            {
                SwitchOffAt.Remove(bot);
                continue;
            }
            // A short reaction time, different for every bot.
            if (!SwitchOffAt.TryGetValue(bot, out var at))
            {
                SwitchOffAt[bot] = Time.time + UnityEngine.Random.Range(0.5f, 2f);
                continue;
            }
            if (Time.time < at) continue;
            SwitchOffAt.Remove(bot);
            try
            {
                bot.BotLight.TurnOff(false, true);
                LogOnce(bot, light, "calm, switched off its damaged light");
            }
            catch (Exception e)
            {
                Plugin.Verbose($"Bot damaged light: couldn't switch off: {e.Message}");
            }
        }
    }
}

/// <summary>A calm bot doesn't switch on a badly damaged weapon light (vanilla AI and SAIN both go through this).</summary>
public class BotDamagedLightOnPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(BotLight), nameof(BotLight.TurnOn));

    [PatchPrefix]
    public static bool Prefix(BotLight __instance)
    {
        try
        {
            if (Plugin.DamagedDevices?.Value == false) return true;
            var owner = ((BotData)__instance)._owner;
            var light = BotDamagedLights.LightOf(owner);
            if (!BotDamagedLights.IsBadlyDamaged(light) || !BotDamagedLights.IsCalm(owner)) return true;
            BotDamagedLights.LogOnce(owner, light, "damaged light kept off");
            return false;
        }
        catch
        {
            return true; // never break the bot's own light logic
        }
    }
}
