using System;
using BepInEx.Configuration;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;

namespace BatteriesRecharged.Client;

/// <summary>Keep Better Flashlights' automatic flicker off so low battery controls the effect.</summary>
internal static class BetterFlashlightsCompat
{
    internal const string Guid = "com.custom.flashlightmodifier";

    internal static void Apply()
    {
        if (!IL2CPPChainloader.Instance.Plugins.TryGetValue(Guid, out var info) || info.Instance is not BasePlugin plugin)
            return;

        try
        {
            if (!plugin.Config.TryGetEntry<bool>("4. Flickering Simulation", "Enable Auto Flickering", out var flicker))
            {
                Plugin.Log.LogWarning("Better Flashlights: its flickering setting wasn't found.");
                return;
            }

            flicker.Value = false;
            flicker.SettingChanged += (_, _) => { if (flicker.Value) flicker.Value = false; };
            AccessTools.Field(typeof(ConfigEntryBase), "<Description>k__BackingField")
                ?.SetValue(flicker, new ConfigDescription(
                    "Turned off by Batteries Recharged: lights flicker when their battery is nearly empty.",
                    null, new ConfigurationManagerAttributes { ReadOnly = true }));
            Plugin.Log.LogInfo("Better Flashlights found: its auto flickering is off.");
        }
        catch (Exception e)
        {
            Plugin.Log.LogWarning($"Better Flashlights: couldn't change its settings: {e.Message}");
        }
    }
}
