using System;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using HarmonyLib;

namespace BatteriesRecharged.Client;

/// <summary>
/// Better Flashlights (optional) sets every flashlight's intensity each frame. Our low battery dimming runs after it
/// (LateUpdate) and multiplies whatever intensity it set, so its own intensity setting is kept as the full-charge value.
/// One of its settings is changed when it's installed:
///  - Auto flickering: kept off and greyed out in F12, so only a low battery makes a light flicker.
/// Only its config entries are used, through BepInEx: no reference to its DLL.
/// </summary>
internal static class BetterFlashlightsCompat
{
    internal const string Guid = "com.custom.flashlightmodifier";
    private const string Settings = "2. Flashlight Settings", Flicker = "4. Flickering Simulation";

    internal static void Apply(ConfigFile ours)
    {
        if (!Chainloader.PluginInfos.TryGetValue(Guid, out var info) || info.Instance == null) return;
        try
        {
            var theirs = info.Instance.Config;
            theirs.TryGetEntry<float>(Settings, "Intensity", out var intensity);

            if (theirs.TryGetEntry<bool>(Flicker, "Enable Auto Flickering", out var flicker))
            {
                flicker.Value = false;
                flicker.SettingChanged += (_, _) => { if (flicker.Value) flicker.Value = false; };
                Lock(flicker, "Turned off by Batteries Recharged: lights flicker when their battery is nearly empty.");
            }
            else Plugin.Log.LogWarning("Better Flashlights: its flickering setting wasn't found.");

            Plugin.Log.LogInfo($"Better Flashlights found: intensity {intensity?.Value.ToString("0.##") ?? "?"} (its own setting), its flickering is off.");
        }
        catch (Exception e)
        {
            Plugin.Log.LogWarning($"Better Flashlights: couldn't change its settings: {e.Message}");
        }
    }

    /// <summary>Greys a setting out in the F12 menu and gives it a new description.</summary>
    private static void Lock(ConfigEntryBase entry, string why) =>
        AccessTools.Field(typeof(ConfigEntryBase), "<Description>k__BackingField")
            ?.SetValue(entry, new ConfigDescription(why, null, new ConfigurationManagerAttributes { ReadOnly = true }));
}
