using System;
using System.Threading.Tasks;
using BepInEx.Configuration;
using SPT.Common.Http;

namespace BatteriesRecharged.Client;

/// <summary>
/// The F12 debug option "Give test kit": tick it and the server mails you a multimeter and batteries at every charge
/// level the tests need (it springs back to off by itself). The mail arrives in the in-game messages, with the items attached.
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
                "Tick it once: the server mails you a multimeter and batteries at 100, 75, 50, 25, 10 and 0 charge (and other types). " +
                "Pick them up from the messages (the mail icon). It unticks itself afterwards.",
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
                    Plugin.Log.LogInfo("Test kit sent: check your messages for the mail with the items.");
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
