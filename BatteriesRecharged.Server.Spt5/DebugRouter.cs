using System.Text.Json.Serialization;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Utils;
using SPTarkov.Server.Core.Services.Commerce;
using SPTarkov.Server.Core.Utils;
using SPTarkov.Server.Core.Utils.Cloners;
using SPTarkov.Server.Core.Helpers.Items;

namespace BatteriesRecharged.Server;

/// <summary>What the client plugin sends: which batteries, and the charge to give them (0-100).</summary>
public record SetChargeRequest : IRequestData
{
    [JsonPropertyName("itemIds")] public List<string>? ItemIds { get; set; }
    [JsonPropertyName("value")] public double Value { get; set; }
}

/// <summary>The F12 "Recharge speed" (1 = normal).</summary>
public record RechargeSpeedRequest : IRequestData
{
    [JsonPropertyName("value")] public double Value { get; set; }
}

/// <summary>
/// The web routes of the F12 test tools: set a charge, the recharge speed, and the test kit. All of them answer
/// TEST_SETTINGS_OFF while allowClientTestSettings is off in config.json.
///
/// The game normally only tells the server about item changes through its own actions (move, buy, raid end...).
/// There's no action for "change this battery's charge", so a mod adds its own route: SPT finds every class that
/// extends StaticRouter (thanks to [Injectable]) and sends requests for its URLs here.
/// It only ever changes batteries (our battery IDs), never other items.
/// </summary>
[Injectable]
public class DebugRouter(JsonUtil jsonUtil, ProfileHelper profileHelper, MailSendService mail, PresetHelper presets, ICloner cloner,
    ISptLogger<DebugRouter> logger)
    : StaticRouter(jsonUtil,
    [
        new RouteAction<SetChargeRequest>(
            "/batteriesrecharged/debug/setcharge",
            (url, request, sessionId, output, cancellationToken) =>
                ValueTask.FromResult(SetCharge(profileHelper, logger, sessionId, request))),
        new RouteAction<RechargeSpeedRequest>(
            "/batteriesrecharged/debug/rechargespeed",
            (url, request, sessionId, output, cancellationToken) =>
                ValueTask.FromResult(SetRechargeSpeed(logger, sessionId, request))),
        new RouteAction<EmptyRequest>(
            "/batteriesrecharged/debug/testkit",
            (url, request, sessionId, output, cancellationToken) =>
                ValueTask.FromResult(GiveTestKit(mail, presets, cloner, logger, sessionId))),
    ])
{
    // Includes the sealed cell, so wireless devices (earbuds, TEP-300, FLIR RS-32, Ultima, Shakhin) can be set too.
    private static readonly HashSet<string> BatteryIds =
        [..BatteryDefinitions.NewBatteries.Select(b => b.Id), ..BatteryDefinitions.VanillaBatteries, ItemIds.Multimeter, ItemIds.SealedCell];

    /// <summary>Mails the test kit to the player.</summary>
    private static string GiveTestKit(MailSendService mail, PresetHelper presets, ICloner cloner, ISptLogger<DebugRouter> logger, MongoId sessionId)
    {
        if (!ClientConfigRouter.Config.AllowClientTestSettings) return "TEST_SETTINGS_OFF";
        var count = 0;
        foreach (var (text, items) in TestKit.Mails(presets, cloner))
        {
            mail.SendSystemMessageToPlayer(sessionId, text, items);
            count += items.Count;
        }
        logger.Info($"[BatteriesRecharged] Debug: mailed the test kit ({count} items, parts included).");
        return "OK";
    }

    private static string SetRechargeSpeed(ISptLogger<DebugRouter> logger, MongoId sessionId, RechargeSpeedRequest request)
    {
        if (!ClientConfigRouter.Config.AllowClientTestSettings) return "TEST_SETTINGS_OFF";
        BatteryCharger.Settle(sessionId, always: true); // the time until now still counts at the old speed
        if (TestRechargeSpeed.Set(sessionId, request.Value))
            logger.Info($"[BatteriesRecharged] Debug: Charging Station speed is now x{TestRechargeSpeed.For(sessionId)} for profile {sessionId}.");
        return "OK";
    }

    private static string SetCharge(ProfileHelper profiles, ISptLogger<DebugRouter> logger, MongoId sessionId, SetChargeRequest request)
    {
        if (!ClientConfigRouter.Config.AllowClientTestSettings) return "TEST_SETTINGS_OFF"; // locked in config.json
        if (request.ItemIds is not { Count: > 0 } ids) return "NO_ITEM_ID";
        var value = Math.Clamp(request.Value, 0, 100);
        BatteryCharger.Settle(sessionId); // a battery in a bay: earlier charging must not be added on top

        var pmc = profiles.GetPmcProfile(sessionId);
        var done = 0;
        foreach (var id in ids)
        {
            // The battery could be in the PMC's inventory, the Scav's (during a Scav raid), or a Charging Station bay.
            var item = new[] { pmc, profiles.GetScavProfile(sessionId) }
                .Select(p => p?.Inventory?.Items?.FirstOrDefault(i => i.Id.ToString() == id)).FirstOrDefault(i => i is not null);
            if (item is not null && BatteryIds.Contains(item.Template))
            {
                item.Upd ??= new Upd();
                item.Upd.Resource = new UpdResource { Value = value, UnitsConsumed = 0 };
                done++;
                continue;
            }

            var bayItem = pmc is null ? null : ChargingStationArea.FindInProfile(pmc)?.Slots?
                .SelectMany(s => s.Items ?? []).FirstOrDefault(i => i.Id.ToString() == id);
            if (bayItem is null || !BatteryIds.Contains(bayItem.Template)) continue;
            bayItem.Upd ??= new Upd();
            bayItem.Upd.Resource = new UpdResource { Value = value, UnitsConsumed = 0 };
            done++;
        }

        logger.Info($"[BatteriesRecharged] Debug: set {done} of {ids.Count} batteries to {value} charge.");
        return done == ids.Count ? "OK" : $"FOUND {done} OF {ids.Count}"; // in raid, an item found in that raid is not in the profile yet
    }
}
/// <summary>A request with nothing in it.</summary>
public record EmptyRequest : IRequestData;
