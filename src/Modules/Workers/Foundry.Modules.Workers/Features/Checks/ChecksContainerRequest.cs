using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Settings.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Shared;

namespace Foundry.Modules.Workers.Features.Checks;

/// <summary>
/// One Checks Run attempt's container: the worker <paramref name="ImageTag"/>, the checked <paramref name="Commit"/>
/// the Publisher bundled to the run's Hand-off volume, the limits, the host entry that resolves the Package Source
/// Proxy, the proxy <c>nuget.config</c> when the repository declares Package Sources, and whether nested Docker is on.
/// <paramref name="SourceToken"/> is the attempt's Run Source Token, carried even without a proxy config so the output
/// can be redacted of it.
/// </summary>
internal sealed record ChecksContainerRequest(
    ChecksRunId RunId,
    string ImageTag,
    CommitSha Commit,
    WorkerResourceLimitsSnapshot Limits,
    string ExtraHostEntry,
    WorkerNuGetConfig? NuGetConfig,
    RunSourceToken SourceToken,
    bool NestedDocker);
