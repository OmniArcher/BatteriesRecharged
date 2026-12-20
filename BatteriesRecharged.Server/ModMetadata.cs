using SPTarkov.Server.Core.Models.Spt.Mod;
using Range = SemanticVersioning.Range;
using Version = SemanticVersioning.Version;

namespace BatteriesRecharged.Server;

/// <summary>
/// The mod's "ID card". SPT reads this to know the mod's name, version,
/// and which SPT versions it works with.
/// </summary>
#if SPT40
public record ModMetadata : AbstractModMetadata
{
    public override string ModGuid { get; init; } = "com.omnia.batteriesrecharged";
    public override string Name { get; init; } = "BatteriesRecharged";
    public override string Author { get; init; } = "OmniArcher";
    public override List<string>? Contributors { get; init; }
    public override Version Version { get; init; } = new("1.3.1");
    public override Range SptVersion { get; init; } = new("~4.0.0"); // any 4.0.x
    public override List<string>? Incompatibilities { get; init; }
    public override Dictionary<string, Range>? ModDependencies { get; init; }
    public override string? Url { get; init; } = "https://github.com/OmniArcher/BatteriesRecharged";
    public override bool? IsBundleMod { get; init; } = false;
    public override string License { get; init; } = "MIT";
}
#else
public class ModMetadata : IModMetadata
{
    public string ModGuid { get; init; } = "com.omnia.batteriesrecharged";
    public string Name { get; init; } = "BatteriesRecharged";
    public string Author { get; init; } = "OmniArcher";
    public List<string>? Contributors { get; init; }
    public Version Version { get; init; } = new("1.3.1");
#if SPT5
    public Range SptVersion { get; init; } = new("~5.0.0"); // any 5.0.x
#else
    public Range SptVersion { get; init; } = new("~4.1.0"); // any 4.1.x
#endif
    public bool HasPrepatcher { get; init; } = false;
    public List<string>? Incompatibilities { get; init; }
    public Dictionary<string, Range>? ModDependencies { get; init; }
    public string? Url { get; init; } = "https://github.com/OmniArcher/BatteriesRecharged";
    public string License { get; init; } = "MIT";
}
#endif
