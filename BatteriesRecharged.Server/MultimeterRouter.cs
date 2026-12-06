using System.Text.Json.Serialization;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Models.Utils;
using SPTarkov.Server.Core.Utils;

namespace BatteriesRecharged.Server;

/// <summary>What the client sends after a reading out of raid: which multimeter was used.</summary>
public record MultimeterUseRequest : IRequestData
{
    [JsonPropertyName("meterId")] public string? MeterId { get; set; }
}

/// <summary>
/// "/batteriesrecharged/multimeter/use": the client measured a battery OUT of raid. The game has no action for
/// "change this item's charge", so the server lowers the multimeter's charge in the profile itself, and adds the
/// Intellect skill points. In raid the client changes its own copy, and the raid end saves it.
/// </summary>
[Injectable]
public class MultimeterRouter(JsonUtil jsonUtil, ProfileHelper profileHelper, ISptLogger<MultimeterRouter> logger)
    : StaticRouter(jsonUtil,
    [
        new RouteAction<MultimeterUseRequest>(
            "/batteriesrecharged/multimeter/use",
            (url, request, sessionId, output, cancellationToken) =>
                ValueTask.FromResult(Use(profileHelper, logger, sessionId, request))),
    ])
{
    private static string Use(ProfileHelper profiles, ISptLogger<MultimeterRouter> logger, MongoId sessionId, MultimeterUseRequest request)
    {
        var config = ClientConfigRouter.Config;
        var pmc = profiles.GetPmcProfile(sessionId);
        var meter = pmc?.Inventory?.Items?.FirstOrDefault(i => i.Id.ToString() == request.MeterId);
        if (pmc is null || meter is null) return "NOT_FOUND";
        if (meter.Template != ItemIds.Multimeter) return "NOT_A_MULTIMETER";

        var current = meter.Upd?.Resource?.Value ?? 100; // no saved charge = full
        if (current < config.MultimeterUsePercent) return "NO_POWER";
        meter.Upd ??= new Upd();
        meter.Upd.Resource = new UpdResource { Value = Math.Round(current - config.MultimeterUsePercent, 2), UnitsConsumed = 0 };

        if (config.MultimeterIntellectXp > 0)
            profiles.AddSkillPointsToPlayer(pmc, SkillTypes.Intellect, config.MultimeterIntellectXp, true);

        if (config.DebugLogging)
            logger.Info($"[BatteriesRecharged] Multimeter {request.MeterId}: {current} -> {meter.Upd.Resource.Value}, Intellect +{config.MultimeterIntellectXp}.");
        return "OK";
    }
}
