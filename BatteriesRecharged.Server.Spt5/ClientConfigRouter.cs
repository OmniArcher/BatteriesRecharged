using System.Text.Json.Serialization;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Utils;

namespace BatteriesRecharged.Server;

/// <summary>Everything the client plugin needs to know, sent as JSON.</summary>
public record ClientConfig
{
    /// <summary>Global drain speed multiplier from config.json.</summary>
    [JsonPropertyName("drainMultiplier")] public double DrainMultiplier { get; init; }

    /// <summary>Every device with a battery slot: its category (e.g. "NightVision") and hours per full battery.</summary>
    [JsonPropertyName("devices")] public Dictionary<string, ClientDevice> Devices { get; init; } = new();

    /// <summary>Hours to charge each rechargeable battery from 0 to 100 at the Charging Station.</summary>
    [JsonPropertyName("chargeHours")] public Dictionary<string, double> ChargeHours { get; init; } = new();

    /// <summary>How muffled a dead headset sounds: "None", "Low" or "High".</summary>
    [JsonPropertyName("deadHeadsetMuffle")] public string DeadHeadsetMuffle { get; init; } = "Low";

    /// <summary>Can headsets be switched off? If not, they're always on while worn.</summary>
    [JsonPropertyName("headsetPowerSwitch")] public bool HeadsetPowerSwitch { get; init; } = true;

    /// <summary>May players use the F12 test tools (drain multiplier, debug drain)?</summary>
    [JsonPropertyName("allowClientTestSettings")] public bool AllowClientTestSettings { get; init; } = false;

    /// <summary>Charge (0-100) the multimeter uses for one reading.</summary>
    [JsonPropertyName("multimeterUsePercent")] public double MultimeterUsePercent { get; init; } = 2;

    /// <summary>Intellect skill points for one reading (the client adds them in raid).</summary>
    [JsonPropertyName("multimeterIntellectXp")] public double MultimeterIntellectXp { get; init; } = 2;

    /// <summary>The Charging Station's area type number.</summary>
    [JsonPropertyName("stationAreaType")] public int StationAreaType { get; init; } = ChargingStationArea.AreaTypeNumber;
}

public record ClientDevice
{
    [JsonPropertyName("category")] public string Category { get; init; } = "";
    [JsonPropertyName("hours")] public double Hours { get; init; }
    /// <summary>How many battery cells (slots) the device has.</summary>
    [JsonPropertyName("cells")] public int Cells { get; init; } = 1;
    /// <summary>Wireless: the device has a built-in cell and charges on a wireless bay.</summary>
    [JsonPropertyName("wireless")] public bool Wireless { get; init; }
    /// <summary>Etched: the sight's reticle stays visible (unlit) with no power.</summary>
    [JsonPropertyName("etched")] public bool Etched { get; init; }
}

/// <summary>
/// Serves the client plugin its settings at "/batteriesrecharged/clientconfig".
/// The plugin asks once when it first needs them. This keeps all settings in the server's config.json,
/// so in Fika everybody uses the host's settings.
/// </summary>
[Injectable]
public class ClientConfigRouter(JsonUtil jsonUtil)
    : StaticRouter(jsonUtil,
    [
        new RouteAction<EmptyRequestData>(
            "/batteriesrecharged/clientconfig",
            (url, request, sessionId, output, cancellationToken) => ValueTask.FromResult(jsonUtil.Serialize(Build()) ?? "{}")),
    ])
{
    /// <summary>Filled in by the mod at startup: device ID → category name, for every device given a battery slot.</summary>
    public static readonly Dictionary<string, string> DeviceCategories = new();
    public static readonly Dictionary<string, int> DeviceCells = new();
    public static readonly Dictionary<string, double> DeviceHours = new();
    public static readonly HashSet<string> WirelessDevices = [];
    public static readonly HashSet<string> EtchedDevices = [];
    public static ModConfig Config = new();

    private static ClientConfig Build() => new()
    {
        DrainMultiplier = Config.DrainMultiplier,
        DeadHeadsetMuffle = Config.DeadHeadsetMuffle,
        HeadsetPowerSwitch = Config.HeadsetPowerSwitch,
        AllowClientTestSettings = Config.AllowClientTestSettings,
        Devices = DeviceCategories.ToDictionary(
            kv => kv.Key,
            kv => new ClientDevice
            {
                Category = kv.Value,
                Cells = DeviceCells.GetValueOrDefault(kv.Key, 1),
                Wireless = WirelessDevices.Contains(kv.Key),
                Etched = EtchedDevices.Contains(kv.Key),
                Hours = DeviceHours.TryGetValue(kv.Key, out var own) ? own // this device's own runtime (S&M PRT radios, devices.json)
                    : Config.DeviceRuntimeHours.TryGetValue(kv.Value, out var h) ? Math.Max(0.01, h) : 5,
            }),
        ChargeHours = BatteryDefinitions.ChargeableIds.Append(ItemIds.SealedCell).ToDictionary(id => id, id => Config.ChargeHoursFor(id)), // with the multimeter and the sealed cell
        MultimeterUsePercent = Config.MultimeterUsePercent,
        MultimeterIntellectXp = Config.MultimeterIntellectXp,
    };
}
