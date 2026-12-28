using Foundry.Modules.Monitoring.Contracts.Commands;
using Foundry.Modules.Settings.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;

namespace Foundry.Modules.Workers.Features.Publisher.Restore;

/// <summary>
/// The files a person allowed on <paramref name="Branch"/>, for the Publisher's run-less restore mode to restore from the
/// branch's history in one commit as <paramref name="Identity"/>, pushed leased on <paramref name="ExpectedHead"/>,
/// under the Publish limits.
/// </summary>
internal sealed record RestoreRequest(
    Uri CloneUrl,
    string GitPat,
    BranchName Branch,
    CommitSha ExpectedHead,
    CommitIdentity Identity,
    IReadOnlyList<RevertedFileRestoreFile> Files,
    WorkerResourceLimitsSnapshot Limits);
