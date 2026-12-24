using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using HarmonyLib;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Utils;
using SPTarkov.Server.Core.Utils;

namespace BatteriesRecharged.Server;

/// <summary>
/// The F12 "Brutal Realistic" option. It turns on the crossover between Component Wear, Damageable Weapons and this mod:
/// hits wear devices (client), and Component Wear gives lights, lasers and scopes a durability (server, here).
///
/// The client cannot change a server setting by itself, so it sends the choice to BrutalRouter. It is saved in
/// brutal.json in this mod's folder (config.json has comments that a rewrite would lose). The server reads it at start,
/// so a change needs a server restart. Component Wear's own config.json is never touched: we make its
/// ServerSettings.IsEnabled say "yes" for Optics and TacticalDevices.
/// </summary>
internal static class BrutalRealistic
{
    internal static readonly string File =
        Path.Combine(Path.GetDirectoryName(typeof(BrutalRealistic).Assembly.Location) ?? ".", "brutal.json");

    /// <summary>The saved choice (read once at server start).</summary>
    internal static bool Enabled { get; set; }

    /// <summary>The choice this server started with (the one Component Wear got).</summary>
    internal static bool Started { get; private set; }

    internal static void Load()
    {
        try
        {
            Enabled = System.IO.File.Exists(File) &&
                      JsonSerializer.Deserialize<BrutalRequest>(System.IO.File.ReadAllText(File))?.Enabled == true;
        }
        catch
        {
            Enabled = false;
        }
        Started = Enabled;
    }

    internal static void Save(bool enabled) =>
        System.IO.File.WriteAllText(File, JsonSerializer.Serialize(new BrutalRequest { Enabled = enabled }));
}

public record BrutalRequest : IRequestData
{
    [JsonPropertyName("enabled")] public bool Enabled { get; set; }
}

/// <summary>"/batteriesrecharged/brutal": the client says what the F12 option is now. The answer says what the server runs with.</summary>
[Injectable]
public class BrutalRouter(JsonUtil jsonUtil, ISptLogger<BrutalRouter> logger)
    : StaticRouter(jsonUtil,
    [
        new RouteAction<BrutalRequest>(
            "/batteriesrecharged/brutal",
            (url, request, sessionId, output, cancellationToken) => ValueTask.FromResult(Set(logger, request))),
    ])
{
    private static string Set(ISptLogger<BrutalRouter> logger, BrutalRequest request)
    {
        try
        {
            if (request.Enabled != BrutalRealistic.Enabled)
            {
                BrutalRealistic.Save(request.Enabled);
                logger.Info($"[BatteriesRecharged] Brutal Realistic saved as {(request.Enabled ? "ON" : "OFF")}. Restart the server to apply it to Component Wear.");
            }
            return request.Enabled == BrutalRealistic.Started ? "OK" : "RESTART"; // the server runs with the choice it started with
        }
        catch (Exception ex)
        {
            logger.Warning($"[BatteriesRecharged] Could not save brutal.json: {ex.Message}");
            return "ERROR";
        }
    }
}

/// <summary>
/// Makes Component Wear treat its "Optics" and "TacticalDevices" categories as enabled. Component Wear asks
/// ServerSettings.IsEnabled(part) once per item when it loads, so this must be in place before it loads (our mod loads
/// first on SPT 4.1). Found by name: the mod works without Component Wear.
/// </summary>
public class ComponentWearBrutalPatch : AbstractPatch
{
    /// <summary>How many times we said "yes" (0 = nothing was forced: Component Wear absent, off, or loaded before us).</summary>
    internal static int Forced;

    internal static MethodBase? Target =>
        AccessTools.TypeByName("ComponentWear.ServerSettings") is { } type ? AccessTools.Method(type, "IsEnabled") : null;

    protected override MethodBase? GetTargetMethod() => Target;

    [PatchPostfix]
    public static void Postfix(object[] __args, ref bool __result)
    {
        if (__result || !BrutalRealistic.Enabled) return;
        if (__args.Length > 0 && __args[0]?.ToString() is "Optics" or "TacticalDevices")
        {
            __result = true;
            Interlocked.Increment(ref Forced);
        }
    }
}

/// <summary>
/// Night vision and thermal goggles are left out by Component Wear (its category search stops at them). With Brutal
/// Realistic on, they get the same condition as its "Optics" parts: after Component Wear has loaded, each goggle's
/// template gets Optics' marker (RepairSpeed 23012: the client reads it and adds the condition), a durability, and
/// a place in CW's part list and repair filters, so repair kits and traders can repair them and raid-end saves keep
/// their condition. Every step is guarded: if Component Wear changes, the goggles simply keep no condition.
/// </summary>
public class ComponentWearGogglePatch : AbstractPatch
{
    private const int OpticsMarker = 23012;

    internal static MethodBase? Target =>
        AccessTools.TypeByName("ComponentWear.ServerLoad") is { } type ? AccessTools.Method(type, "OnLoadAsync") : null;

    internal static Action<string>? Log;

    protected override MethodBase? GetTargetMethod() => Target;

    [PatchPostfix]
    public static void Postfix(object __instance)
    {
        try
        {
            if (!BrutalRealistic.Enabled || BotDeviceWear.Templates is not { } templates) return;
            var goggles = ClientConfigRouter.DeviceCategories
                .Where(kv => kv.Value is "NightVision" or "ThermalVision")
                .Select(kv => new MongoId(kv.Key)).Where(templates.ContainsKey).ToList();
            if (goggles.Count == 0) return;

            var serverLoad = __instance.GetType();
            var parts = AccessTools.Field(serverLoad, "Parts")?.GetValue(null) as System.Collections.IDictionary;
            var kind = AccessTools.TypeByName("ComponentWear.PartKind");
            var extended = kind != null ? Enum.Parse(kind, "Extended") : null;

            foreach (var id in goggles)
            {
                var props = templates[id].Properties;
                if (props is null) continue;
                props.Durability = 100;
                props.MaxDurability = 100;
                props.RepairSpeed = OpticsMarker;
#if SPT5 // not nullable on 5.0
                props.RepairCost = props.RepairCost > 0 ? Math.Min(props.RepairCost, 6) : 6;
#else
                props.RepairCost = props.RepairCost is > 0 ? Math.Min(props.RepairCost.Value, 6) : 6;
#endif
                props.MinRepairDegradation ??= 0;
                props.MaxRepairDegradation ??= 0.012;
                props.MinRepairKitDegradation ??= 0;
                props.MaxRepairKitDegradation ??= 0.01;
                if (parts != null && extended != null) parts[id] = extended;
            }

            // Repair kits list what they can repair (their target filter names weapons); so does the Firearms strategy.
            foreach (var item in templates.Values)
            {
                var filter = item.Properties?.TargetItemFilter;
                if (filter != null && filter.Contains(BaseClasses.WEAPON))
                    item.Properties!.TargetItemFilter = filter.Concat(goggles).Distinct().ToArray();
            }
            var globals = Traverse.Create(__instance).Field("globals").GetValue();
            var firearms = globals == null ? null : Traverse.Create(globals).Property("Configuration").Property("RepairSettings")
                .Property("RepairStrategies").Property("Firearms");
            if (firearms?.Property("Filter").GetValue() is string[] repairFilter)
                firearms.Property("Filter").SetValue(repairFilter.Concat(goggles.Select(g => g.ToString())).Distinct().ToArray());

            Log?.Invoke($"Brutal Realistic: {goggles.Count} night vision and thermal goggles given a Component Wear condition" +
                        (parts == null ? " (CW's part list not found: raid-end saving may not keep it)." : "."));
        }
        catch (Exception ex)
        {
            Log?.Invoke($"WARNING: Brutal Realistic could not give goggles a condition: {ex.Message}");
        }
    }
}
