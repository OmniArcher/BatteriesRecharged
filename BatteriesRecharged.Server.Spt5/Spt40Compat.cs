// SPT 4.0.x adapter. The mod code uses the SPT 4.1 names; this file maps them to SPT 4.0.
// The whole file is empty in the normal 4.1 build.
#if SPT40

// Where the same classes live in SPT 4.0.
global using SPTarkov.Server.Core.Generators;
global using SPTarkov.Server.Core.Helpers;
global using SPTarkov.Server.Core.Models.Utils;
global using SPTarkov.Server.Core.Services;
global using SPTarkov.Server.Core.Services.Mod;

// SPT 4.1 gives each database table its own class. SPT 4.0 has the same data in DatabaseService.
global using TemplateTable = SPTarkov.Server.Core.Models.Spt.Templates.Templates;
global using BotTable = SPTarkov.Server.Core.Models.Spt.Bots.Bots;
global using HideoutTable = SPTarkov.Server.Core.Models.Spt.Hideout.Hideout;
global using LocaleTable = SPTarkov.Server.Core.Models.Spt.Server.LocaleBase;
global using LocationTable = SPTarkov.Server.Core.Models.Spt.Server.Locations;
global using TradersTable = System.Collections.Generic.Dictionary<
    SPTarkov.Server.Core.Models.Common.MongoId, SPTarkov.Server.Core.Models.Eft.Common.Tables.Trader>;

// Namespaces that only exist in SPT 4.1. Declared empty, so the "using" lines in other files still compile.
namespace SPTarkov.Common.Models.Logging { }
namespace SPTarkov.Server.Core.Generators.Loot { }
namespace SPTarkov.Server.Core.Helpers.Bot { }
namespace SPTarkov.Server.Core.Helpers.Profile { }
namespace SPTarkov.Server.Core.Helpers.Server { }
namespace SPTarkov.Server.Core.Models.Spt.Tables { }
namespace SPTarkov.Server.Core.Services.Commerce { }
namespace SPTarkov.Server.Core.Services.Modding.Custom { }
namespace SPTarkov.Server.Core.Services.Profile { }

namespace BatteriesRecharged.Server
{
    using System.Reflection;
    using SPTarkov.Server.Core.Models.Common;
    using SPTarkov.Server.Core.Models.Spt.Mod;

    /// <summary>
    /// SPT 4.1 passes a cancellation token to route actions; SPT 4.0 does not.
    /// This class has the same name as SPT's, and a name in our own namespace wins, so the routers need no change.
    /// </summary>
    public record RouteAction<TRequest> : SPTarkov.Server.Core.DI.RouteAction<TRequest>
        where TRequest : class
    {
        public RouteAction(string url, Func<string, TRequest, MongoId, string?, CancellationToken, ValueTask<string>> action)
            : base(url, (u, request, sessionId, output) => action(u, request, sessionId, output, CancellationToken.None))
        {
        }
    }

    public record Spt40CreateItemResult(bool Success, List<string>? Errors);

    public static class Spt40Extensions
    {
        /// <summary>SPT 4.1 also takes the calling mod's assembly, and its result has a non-null Success.</summary>
        public static Spt40CreateItemResult CreateItemFromClone(
            this CustomItemService service, NewItemFromCloneDetails details, Assembly modAssembly)
        {
            var result = service.CreateItemFromClone(details);
            return new Spt40CreateItemResult(result.Success == true, result.Errors);
        }
    }
}

#endif
