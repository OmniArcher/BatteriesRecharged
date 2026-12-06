using System;
using System.Threading.Tasks;
using BepInEx.Configuration;
using SPT.Common.Http;

namespace BatteriesRecharged.Client;

/// <summary>
/// The F12 "Brutal Realistic" option: the crossover between Component Wear, Damageable Weapons and this mod.
/// On the client it switches on hits that wear devices (Damageable Weapons, step 3). On the server it makes Component
/// Wear give lights, lasers and scopes a durability. The server reads the choice at start, so a change needs a restart:
/// the client tells the server on start and on every change, and the server's answer is logged.
/// </summary>
internal static class BrutalRealisticOption
{
    internal static ConfigEntry<bool> Entry;

    internal static bool On => Entry != null && Entry.Value;

    internal static void Bind(ConfigFile config)
    {
        Entry = config.Bind(
            "Effects",
            "Brutal Realistic",
            false,
            "Turns on the crossover with Component Wear and Damageable Weapons: Component Wear gives lights, lasers and scopes a " +
            "condition, and bullet hits wear them. Needs both mods. The server must be restarted after a change.");
        Entry.SettingChanged += (_, __) => Tell();
        Tell();
    }

    /// <summary>Sends the choice to the server in the background (the game must not wait for it).</summary>
    private static void Tell()
    {
        if (ServerSettings.ServerMissing) return;
        var json = $"{{\"enabled\":{(On ? "true" : "false")}}}";
        Task.Run(async () =>
        {
            try
            {
                var reply = await RequestHandler.PostJsonAsync("/batteriesrecharged/brutal", json);
                if (reply != null && reply.Contains("RESTART"))
                    Plugin.Log.LogWarning($"Brutal Realistic is {(On ? "ON" : "OFF")}: restart the SPT server to apply it to Component Wear.");
                else
                    Plugin.Verbose($"Brutal Realistic {(On ? "ON" : "OFF")}: server says {reply}");
            }
            catch (Exception e)
            {
                if (ServerSettings.CheckServerMissing(e)) return; // Plugin.Update() reports it
                Plugin.Verbose($"Brutal Realistic: couldn't reach the server: {e.Message}");
            }
        });
    }
}
