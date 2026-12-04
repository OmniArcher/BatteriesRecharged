using System.Text.Json.Serialization;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Utils;
using SPTarkov.Server.Core.Utils;

namespace BatteriesRecharged.Server;

/// <summary>What the client plugin sends: which light, on or off, and its mode.</summary>
public record SetLightRequest : IRequestData
{
    [JsonPropertyName("itemId")] public string? ItemId { get; set; }
    [JsonPropertyName("on")] public bool On { get; set; }
    [JsonPropertyName("mode")] public int Mode { get; set; }
}

/// <summary>
/// Saves a light's switch position when you use "Turn On" / "Turn Off" in the stash.
/// The game has no server action for lights (they normally only change in a raid), so the plugin calls this route.
/// It only changes devices that have a battery slot, never other items.
/// </summary>
[Injectable]
public class LightRouter(JsonUtil jsonUtil, ProfileHelper profileHelper)
    : StaticRouter(jsonUtil,
    [
        new RouteAction<SetLightRequest>(
            "/batteriesrecharged/setlight",
            (url, request, sessionId, output, cancellationToken) =>
                ValueTask.FromResult(SetLight(profileHelper, sessionId, request))),
    ])
{
    private static string SetLight(ProfileHelper profiles, MongoId sessionId, SetLightRequest request)
    {
        if (string.IsNullOrEmpty(request.ItemId)) return "NO_ITEM_ID";
        foreach (var profile in new[] { profiles.GetPmcProfile(sessionId), profiles.GetScavProfile(sessionId) })
        {
            var item = profile?.Inventory?.Items?.FirstOrDefault(i => i.Id.ToString() == request.ItemId);
            if (item is null) continue;
            if (!ClientConfigRouter.DeviceCategories.ContainsKey(item.Template.ToString())) return "NOT_A_DEVICE";
            item.Upd ??= new Upd();
            item.Upd.Light = new UpdLight { IsActive = request.On, SelectedMode = request.Mode };
            return "OK";
        }
        return "NOT_FOUND";
    }
}
