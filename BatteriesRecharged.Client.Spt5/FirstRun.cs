using System.Collections.Generic;

namespace BatteriesRecharged.Client;

/// <summary>
/// One log line the first time a patch really does something, so a test can prove that it took effect.
/// ("Enabled patch" only says that it was installed: on 5.0 a patched method can be compiled into its callers.)
/// </summary>
public static class FirstRun
{
    private static readonly HashSet<string> Logged = [];

    public static void Log(string text)
    {
        if (Logged.Add(text)) Plugin.Log.LogInfo($"First run: {text}");
    }
}
