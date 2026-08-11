using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Spt.Mod;
using Range = SemanticVersioning.Range;
using Version = SemanticVersioning.Version;

namespace soloSquadmate.Server;

public sealed class SoloSquadmateServerMetadata : IModMetadata
{
    public string ModGuid { get; init; } = "local.solosquadmate.server";
    public string Name { get; init; } = "SoloSquadmate Server";
    public string Author { get; init; } = "local";
    public List<string>? Contributors { get; init; }
    public Version Version { get; init; } = new("0.2.0");
    public Range SptVersion { get; init; } = new(">=4.0.0 <5.0.0");
    public bool HasPrepatcher { get; init; } = false;
    public List<string>? Incompatibilities { get; init; }
    public Dictionary<string, Range>? ModDependencies { get; init; }
    public string? Url { get; init; }
    public string License { get; init; } = "Personal use only";
}

[Injectable(TypePriority = OnLoadOrder.PostLoad + 1)]
public class SoloSquadmateServerPlugin(ISptLogger<SoloSquadmateServerPlugin> logger) : IOnLoad
{
    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        logger.Info($"SoloSquadmate server mod loaded (build {BuildStamp.Value})");
        return Task.CompletedTask;
    }
}
