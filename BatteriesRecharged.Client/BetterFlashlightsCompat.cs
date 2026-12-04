using System;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using HarmonyLib;

namespace BatteriesRecharged.Client;

/// <summary>
/// Better Flashlights (optional) sets every flashlight's intensity each frame. Our low battery dimming runs after it
/// (LateUpdate), so it dims from whatever intensity is set there. Two of its settings are changed when it's installed:
///  - Intensity: its default of 15 turns the beam's centre solid white, so the default becomes 5. A value still at 15
///    is moved to 5 once; after that the setting is the player's.
///  - Auto flickering: kept off and greyed out in F12, so only a low battery makes a light flicker.
/// Only its config entries are used, through BepInEx: no reference to its DLL.
/// </summary>
internal static class BetterFlashlightsCompat
{
    internal const string Guid = "com.custom.flashlightmodifier";
    private const string Settings = "2. Flashlight Settings", Flicker = "4. Flickering Simulation";
    private const float TheirIntensity = 15f, OurIntensity = 5f;

    internal static void Apply(ConfigFile ours)
    {
        if (!Chainloader.PluginInfos.TryGetValue(Guid, out var info) || info.Instance == null) return;
        try
        {
            var theirs = info.Instance.Config;
            var lowered = ours.Bind("Compatibility", "Better Flashlights intensity lowered", false,
                new ConfigDescription("Remembers that Better Flashlights' intensity was lowered once. Untick to lower it again at the next start.",
                    null, new ConfigurationManagerAttributes { IsAdvanced = true }));

            if (theirs.TryGetEntry<float>(Settings, "Intensity", out var intensity))
            {
                AccessTools.Field(typeof(ConfigEntryBase), "<DefaultValue>k__BackingField")?.SetValue(intensity, OurIntensity);
                if (!lowered.Value)
                {
                    if (UnityEngine.Mathf.Approximately(intensity.Value, TheirIntensity)) intensity.Value = OurIntensity;
                    lowered.Value = true;
                }
            }
            else Plugin.Log.LogWarning("Better Flashlights: its intensity setting wasn't found.");

            if (theirs.TryGetEntry<bool>(Flicker, "Enable Auto Flickering", out var flicker))
            {
                flicker.Value = false;
                flicker.SettingChanged += (_, _) => { if (flicker.Value) flicker.Value = false; };
                Lock(flicker, "Turned off by Batteries Recharged: lights flicker when their battery is nearly empty.");
            }
            else Plugin.Log.LogWarning("Better Flashlights: its flickering setting wasn't found.");

            Plugin.Log.LogInfo($"Better Flashlights found: intensity {intensity?.Value:0.##} (default now {OurIntensity}), its flickering is off.");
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
