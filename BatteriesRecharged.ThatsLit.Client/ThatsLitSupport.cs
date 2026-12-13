using System;
using BepInEx.Configuration;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using HarmonyLib;
using ThatsLit;
using UnityEngine;

namespace BatteriesRecharged.Client;

/// <summary>
/// That's Lit (bastudio.thatslit) makes bots overlook you in the dark and spot you when you are lit. It counts every
/// light and laser you switch on at full strength. This part makes them follow our batteries and wear: a dim, flickering
/// or worn light exposes you less. It lives in its own DLL (see the project file) and is loaded by Plugin only when
/// That's Lit is installed.
///
/// How: That's Lit adds up your devices in Utility.AccumulateDevice (one call per item, "result" = the strongest value
/// so far for light / laser / IR light / IR laser). We remember the result before, and after the call scale what this
/// item added by BatteriesRechargedApi.GetBrightness(item), the same number that dims and flickers the beam on screen.
/// If That's Lit changes that method in a new version, the patch is not applied and one line goes to the log.
/// </summary>
public static class ThatsLitSupport
{
    internal static ConfigEntry<bool> FollowBattery;
    internal static ConfigEntry<bool> GearFailure;
    internal static ConfigEntry<bool> ShowExposure;

    /// <summary>The last device that added to your exposure, and the factor we applied (for the readout).</summary>
    internal static Item LastItem;
    internal static float LastFactor = 1f;

    private static ExposureReadout _readout;

    /// <summary>Called by Plugin through reflection, once.</summary>
    public static void Init(ConfigFile config)
    {
        FollowBattery = config.Bind("That's Lit", "Lights follow battery and wear", true,
            "With That's Lit: a dim, flickering or worn light or laser exposes you less to bots, like it shows less on screen.");
        GearFailure = config.Bind("That's Lit", "Dead and worn gear helps bots less", true,
            "With That's Lit: a bot's night vision goggles, night vision scope or thermal scope give it no bonus when the device has no power or is broken, " +
            "and a smaller one when it is worn (it also stops during the brownouts of a damaged device).");
        ShowExposure = config.Bind("That's Lit", "Show exposure readout", false,
            new ConfigDescription(
                "Shows That's Lit's numbers for you on screen (brightness, light, laser) and the factor from your last device, for testing.",
                null, new ConfigurationManagerAttributes { IsAdvanced = true }));

        var target = AccessTools.Method(typeof(Utility), "AccumulateDevice");
        if (target == null)
        {
            Plugin.Log.LogWarning("That's Lit found, but its Utility.AccumulateDevice is not there (new version?). Lights will not follow the battery for bots.");
        }
        else
        {
            new Harmony("batteriesrecharged.thatslit").Patch(target,
                prefix: new HarmonyMethod(typeof(DevicePatch), nameof(DevicePatch.Prefix)),
                postfix: new HarmonyMethod(typeof(DevicePatch), nameof(DevicePatch.Postfix)));
            Plugin.Log.LogInfo("That's Lit found: your lights and lasers count less with a low battery or wear.");
        }

        var harmony = new Harmony("batteriesrecharged.thatslit.gear");
        PatchGear(harmony, AccessTools.Method(typeof(ThatsLitCompat), "FindGoggle"), nameof(BotGearPatch.Goggle), "goggle");
        PatchGear(harmony, AccessTools.Method(typeof(ThatsLitCompat), "FindScope"), nameof(BotGearPatch.Scope), "scope");

        var host = new GameObject("BatteriesRechargedExposureReadout");
        UnityEngine.Object.DontDestroyOnLoad(host);
        _readout = host.AddComponent<ExposureReadout>();
        _readout.enabled = ShowExposure.Value; // an enabled component's OnGUI runs every frame: off unless asked for
        ShowExposure.SettingChanged += (_, __) => _readout.enabled = ShowExposure.Value;
    }

    private static void PatchGear(Harmony harmony, System.Reflection.MethodBase target, string postfix, string what)
    {
        if (target == null)
        {
            Plugin.Log.LogWarning($"That's Lit found, but its way to find a bot's {what} bonus is not there (new version?). Dead and worn {what}s will still give bots their bonus.");
            return;
        }
        harmony.Patch(target, postfix: new HarmonyMethod(typeof(BotGearPatch), postfix));
        Plugin.Log.LogInfo($"That's Lit found: a bot's {what} bonus follows the device's power and wear.");
    }
}

internal static class DevicePatch
{
    public static void Prefix(ThatsLitCompat.DeviceMode result, out ThatsLitCompat.DeviceMode __state) => __state = result;

    public static void Postfix(Item it, ref ThatsLitCompat.DeviceMode result, ThatsLitCompat.DeviceMode __state)
    {
        try
        {
            if (it == null || ThatsLitSupport.FollowBattery?.Value != true) return;
            var light = result.light > __state.light;
            var laser = result.laser > __state.laser;
            var irLight = result.irLight > __state.irLight;
            var irLaser = result.irLaser > __state.irLaser;
            if (!light && !laser && !irLight && !irLaser) return; // this item added nothing (another one is stronger)

            var k = BatteriesRechargedApi.GetBrightness(it);
            ThatsLitSupport.LastItem = it;
            ThatsLitSupport.LastFactor = k;
            if (k >= 0.999f) return;
            // Only the values this item raised are scaled; the others come from stronger devices and stay.
            if (light) result.light = Mathf.Max(__state.light, result.light * k);
            if (laser) result.laser = Mathf.Max(__state.laser, result.laser * k);
            if (irLight) result.irLight = Mathf.Max(__state.irLight, result.irLight * k);
            if (irLaser) result.irLaser = Mathf.Max(__state.irLaser, result.irLaser * k);
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"That's Lit light scaling: {e.Message}");
        }
    }
}

/// <summary>On-screen numbers for testing (F12 > That's Lit > Show exposure readout). Only runs while the setting is on.</summary>
internal class ExposureReadout : MonoBehaviour
{
    private GUIStyle _style;

    private void OnGUI()
    {
        var player = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance.MainPlayer : null;
        if (player == null) return;
        _style ??= new GUIStyle(GUI.skin.box) { fontSize = 14, alignment = TextAnchor.UpperLeft, normal = { textColor = Color.white } };

        var last = ThatsLitSupport.LastItem;
        var text = "That's Lit exposure\n" +
                   $"brightness {ThatsLitAPI.GetBrightnessScore(player):0.00}   ambience {ThatsLitAPI.GetAmbienceBrightnessScore(player):0.00}\n" +
                   $"light {ThatsLitAPI.GetMainVisibleLight(player):0.00}   laser {ThatsLitAPI.GetMainVisibleLaser(player):0.00}   " +
                   $"IR light {ThatsLitAPI.GetMainIRLight(player):0.00}   IR laser {ThatsLitAPI.GetMainIRLaser(player):0.00}\n" +
                   (last == null ? "last device: none" : $"last device: {last.ShortName.Localized()}  x{ThatsLitSupport.LastFactor:0.00}");
        GUI.Box(new Rect(12f, 140f, 470f, 92f), text, _style);
    }
}
