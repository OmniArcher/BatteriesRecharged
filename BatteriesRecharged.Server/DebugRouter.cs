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
public class DebugRouter(JsonUtil jsonUtil, ProfileHelper profileHelper, MailSendService mail, ISptLogger<DebugRouter> logger)
    : StaticRouter(jsonUtil,
    [
        new RouteAction<SetChargeRequest>(
            "/batteriesrecharged/debug/setcharge",
            (url, request, sessionId, output, cancellationToken) =>
                ValueTask.FromResult(SetCharge(profileHelper, logger, sessionId, request))),
        new RouteAction<EmptyRequest>(
            "/batteriesrecharged/debug/testkit",
            (url, request, sessionId, output, cancellationToken) =>
                ValueTask.FromResult(GiveTestKit(mail, logger, sessionId))),
    ])
{
    // Includes the sealed cell, so wireless devices (earbuds, TEP-300, FLIR RS-32, Ultima, Shakhin) can be drained too.
    private static readonly HashSet<string> BatteryIds =
        [..BatteryDefinitions.NewBatteries.Select(b => b.Id), ..BatteryDefinitions.VanillaBatteries, ItemIds.Multimeter, ItemIds.SealedCell];

    /// <summary>The test kit: (item, charge) pairs. Each item is one stack of 1 with its own charge.</summary>
    private static readonly (string Template, double Charge)[] Kit =
    [
        (ItemIds.Multimeter, 100),
        (ItemIds.AABattery, 100), (ItemIds.AABattery, 75), (ItemIds.AABattery, 50), (ItemIds.AABattery, 25), (ItemIds.AABattery, 10), (ItemIds.AABattery, 0),
        (ItemIds.NiMH_AA, 100), (ItemIds.NiMH_AA, 50), (ItemIds.NiMH_AA, 10), (ItemIds.NiMH_AA, 0),
        (ItemIds.CR123A, 100), (ItemIds.CR123A, 10),
        (ItemIds.CR2032, 100), (ItemIds.CR2032, 10),
        (ItemIds.Li18650, 50), (ItemIds.RCR123A, 50), (ItemIds.NiMH_AAA, 50),
        (ItemIds.AAA, 100), (ItemIds.DBattery, 100),
    ];

    /// <summary>Mails the test kit to the player: a multimeter and batteries at the charge levels the tests need.</summary>
    private static string GiveTestKit(MailSendService mail, ISptLogger<DebugRouter> logger, MongoId sessionId)
    {
        if (!ClientConfigRouter.Config.AllowClientTestSettings) return "TEST_SETTINGS_OFF";
        var items = Kit.Select(k => new Item
        {
            Id = new MongoId(),
            Template = k.Template,
            Upd = k.Template == ItemIds.Multimeter || BatteryDefinitions.VanillaBatteries.Contains(k.Template) || BatteryDefinitions.NewBatteries.Any(b => b.Id == k.Template)
                ? new Upd { StackObjectsCount = 1, Resource = new UpdResource { Value = k.Charge, UnitsConsumed = 0 } }
                : new Upd { StackObjectsCount = 1 },
        }).ToList();
        mail.SendSystemMessageToPlayer(sessionId, "BatteriesRecharged test kit: a multimeter and batteries at 100, 75, 50, 25, 10 and 0 charge.", items);
        logger.Info($"[BatteriesRecharged] Debug: mailed the test kit ({items.Count} items).");
        return "OK";
    }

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

/// <summary>A request with nothing in it.</summary>
public record EmptyRequest : IRequestData;
