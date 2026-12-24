using System;
using System.Threading.Tasks;
using BepInEx.Configuration;
using SPTushonka.Common.Http;

namespace BatteriesRecharged.Client;

/// <summary>
/// The F12 debug option "Give test kit": tick it and the server mails you everything the
/// in-game tests need (it springs back to off by itself). The mails arrive in the in-game messages, with the items attached.
/// </summary>
internal static class TestKitOption
{
    internal static ConfigEntry<bool> Entry;

    internal static void Bind(ConfigFile config)
    {
        Entry = config.Bind(
            "Debug",
            "Give test kit",
            false,
            new ConfigDescription(
                "Works as a button: tick it once and the server sends three mails, all items found in raid. 1: multimeters, every battery type and pack. " +
                "2: test devices with their mounts and guns. 3: materials for Charging Station levels 1 to 3, and generator fuel. " +
                "Pick them up from the messages. It unticks itself. Does nothing if the server has allowClientTestSettings off.",
                null,
                new ConfigurationManagerAttributes { IsAdvanced = true }));
        Entry.SettingChanged += (_, __) =>
        {
            if (!Entry.Value) return;
            Entry.Value = false; // a button: back to off
            Give();
        };
    }

    private static void Give()
    {
        if (ServerSettings.ServerMissing) return;
        Task.Run(async () =>
        {
            try
            {
                var reply = await RequestHandler.PostJsonAsync("/batteriesrecharged/debug/testkit", "{}");
                if (reply != null && reply.Contains("OK"))
                    Plugin.Log.LogInfo("Test kit sent: check your messages for three mails with the items.");
                else
                    Plugin.Log.LogWarning($"Test kit: the server said {reply} (is 'allowClientTestSettings' on in the server config?).");
            }
            catch (Exception e)
            {
                if (ServerSettings.CheckServerMissing(e)) return;
                Plugin.Log.LogWarning($"Test kit: couldn't reach the server: {e.Message}");
            }
        });
    }
}
