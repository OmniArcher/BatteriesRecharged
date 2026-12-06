using System.Text.Json.Serialization;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Utils;
using SPTarkov.Server.Core.Utils;

namespace BatteriesRecharged.Server;

/// <summary>What the client plugin sends: which battery, and the charge to give it (0-100).</summary>
public record SetChargeRequest : IRequestData
{
    [JsonPropertyName("itemId")] public string? ItemId { get; set; }
    [JsonPropertyName("value")] public double Value { get; set; }
}

/// <summary>
/// A debug-only web route the client plugin calls: "set this battery's charge" (used by the F12 "drain battery" option).
///
/// The game normally only tells the server about item changes through its own actions (move, buy, raid end...).
/// There's no action for "change this battery's charge", so a mod adds its own route: SPT finds every class that
/// extends StaticRouter (thanks to [Injectable]) and sends requests for its URLs here.
/// It only ever changes batteries (our battery IDs), never other items.
/// </summary>
[Injectable]
public class DebugRouter(JsonUtil jsonUtil, ProfileHelper profileHelper, ISptLogger<DebugRouter> logger)
    : StaticRouter(jsonUtil,
    [
        new RouteAction<SetChargeRequest>(
            "/batteriesrecharged/debug/setcharge",
            (url, request, sessionId, output, cancellationToken) =>
                ValueTask.FromResult(SetCharge(profileHelper, logger, sessionId, request))),
    ])
{
    private static readonly HashSet<string> BatteryIds =
        [..BatteryDefinitions.NewBatteries.Select(b => b.Id), ..BatteryDefinitions.VanillaBatteries, ItemIds.Multimeter];

    private static string SetCharge(ProfileHelper profiles, ISptLogger<DebugRouter> logger, MongoId sessionId, SetChargeRequest request)
    {
        if (!ClientConfigRouter.Config.AllowClientTestSettings) return "TEST_SETTINGS_OFF"; // locked in config.json
        if (string.IsNullOrEmpty(request.ItemId)) return "NO_ITEM_ID";
        var value = Math.Clamp(request.Value, 0, 100);

        // The battery could be in the PMC's inventory, the Scav's (during a Scav raid), or a Charging Station bay.
        foreach (var profile in new[] { profiles.GetPmcProfile(sessionId), profiles.GetScavProfile(sessionId) })
        {
            var item = profile?.Inventory?.Items?.FirstOrDefault(i => i.Id.ToString() == request.ItemId);
            if (item is not null)
            {
                if (!BatteryIds.Contains(item.Template)) return "NOT_A_BATTERY";
                item.Upd ??= new Upd();
                item.Upd.Resource = new UpdResource { Value = value, UnitsConsumed = 0 };
                logger.Info($"[BatteriesRecharged] Debug: set battery {request.ItemId} to {value} charge.");
                return "OK";
            }
        }

        var bayItem = ChargingStationArea.FindInProfile(profiles.GetPmcProfile(sessionId)!)?.Slots?
            .SelectMany(s => s.Items ?? []).FirstOrDefault(i => i.Id.ToString() == request.ItemId);
        if (bayItem is not null && BatteryIds.Contains(bayItem.Template))
        {
            bayItem.Upd ??= new Upd();
            bayItem.Upd.Resource = new UpdResource { Value = value, UnitsConsumed = 0 };
            logger.Info($"[BatteriesRecharged] Debug: set battery {request.ItemId} (in a Charging Station bay) to {value} charge.");
            return "OK";
        }

        return "NOT_FOUND";
    }
}
