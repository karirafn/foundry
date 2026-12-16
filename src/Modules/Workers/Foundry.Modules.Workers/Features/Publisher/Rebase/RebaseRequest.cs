using Foundry.Modules.Monitoring.Contracts.Commands;
using Foundry.Modules.Settings.Contracts;
using Foundry.Shared;

namespace Foundry.Modules.Workers.Features.Publisher.Rebase;

/// <summary>
/// One pull request branch for the Publisher's run-less rebase mode to rebase onto the default branch, committed as
/// <paramref name="Identity"/> under the Publish limits. <paramref name="CheckOnly"/> stops before the push, so the run
/// only reports whether the rebase is clean.
/// </summary>
internal sealed record RebaseRequest(
    Uri CloneUrl,
    string GitPat,
    BranchName Branch,
    CommitIdentity Identity,
    WorkerResourceLimitsSnapshot Limits,
    bool CheckOnly);
