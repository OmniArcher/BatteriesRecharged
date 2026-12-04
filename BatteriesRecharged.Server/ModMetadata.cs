using SPTarkov.Server.Core.Models.Spt.Mod;
using Range = SemanticVersioning.Range;
using Version = SemanticVersioning.Version;

namespace BatteriesRecharged.Server;

/// <summary>
/// The mod's "ID card". SPT reads this to know the mod's name, version,
/// and which SPT versions it works with.
/// </summary>
public class ModMetadata : IModMetadata
{
    public string ModGuid { get; init; } = "com.omnia.batteriesrecharged";
    public string Name { get; init; } = "BatteriesRecharged";
    public string Author { get; init; } = "OmniArcher";
    public List<string>? Contributors { get; init; }
    public Version Version { get; init; } = new("1.0.0");
    public Range SptVersion { get; init; } = new("~4.1.0"); // any 4.1.x
    public bool HasPrepatcher { get; init; } = false;
    public List<string>? Incompatibilities { get; init; }
    public Dictionary<string, Range>? ModDependencies { get; init; }
    public string? Url { get; init; } = "https://github.com/OmniArcher/BatteriesRecharged";
    public string License { get; init; } = "MIT";
}
