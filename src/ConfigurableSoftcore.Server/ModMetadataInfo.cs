using SPTarkov.Server.Core.Models.Spt.Mod;
using Range = SemanticVersioning.Range;
using Version = SemanticVersioning.Version;

namespace ConfigurableSoftcore.Server;

public sealed record ModMetadataInfo : IModMetadata
{
    public string ModGuid { get; init; } = "com.thecrimsonfuckr.configurablesoftcore";
    public string Name { get; init; } = "Configurable Softcore";
    public string Author { get; init; } = "TheCrimsonFuckr";
    public List<string>? Contributors { get; init; }
    public Version Version { get; init; } = new("2.0.0");
    public Range SptVersion { get; init; } = new("~4.1.0");
    public bool HasPrepatcher { get; init; }
    public List<string>? Incompatibilities { get; init; }
    public Dictionary<string, Range>? ModDependencies { get; init; }
    public string? Url { get; init; } = "https://github.com/TheCrimsonFckr/TCFConfigurableSoftcore";
    public string License { get; init; } = "MIT";
}
