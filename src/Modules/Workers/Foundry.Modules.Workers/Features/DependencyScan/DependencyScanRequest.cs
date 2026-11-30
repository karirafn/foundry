using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Settings.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;

namespace Foundry.Modules.Workers.Features.DependencyScan;

/// <summary>
/// One run's Dependency Scan: the worker <paramref name="ImageTag"/> to scan with, the reviewed commit and the
/// default-branch head Prepare bundled (their merge base is the scan's base), the run's limits, the host entry that
/// resolves the Package Source Proxy, and the run's proxy <c>nuget.config</c> when its repository declares Package
/// Sources.
/// </summary>
internal sealed record DependencyScanRequest(
    WorkerRunId RunId,
    string ImageTag,
    CommitSha ReviewCommit,
    CommitSha DefaultBranchHead,
    WorkerResourceLimitsSnapshot Limits,
    string ExtraHostEntry,
    WorkerNuGetConfig? NuGetConfig);
