using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Commands;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Modules.Settings.Contracts;
using Foundry.Modules.Settings.Contracts.Queries;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Events;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Publisher;
using Foundry.Modules.Workers.Features.Publisher.Rebase;
using Foundry.Shared;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Workers.Features.Rebasing;

/// <summary>
/// Runs one <see cref="BranchRebaseRequest"/> through the Publisher's rebase mode and raises
/// <see cref="BranchRebaseCompleted"/> through the outbox. The token, committer identity and limits are resolved here,
/// as Publish resolves them, so no event or request carries the token.
/// </summary>
internal sealed class BranchRebase(
    IRepositoryDispatchQueries repositoryDispatchQueries,
    IRunPublishingCommands runPublishingCommands,
    IGlobalSettingsQueries settingsQueries,
    IPublisher publisher,
    IIntegrationEventDispatcher integrationEventDispatcher,
    DbContext dbContext,
    ILogger<BranchRebase> logger)
{
    public async Task RunAsync(BranchRebaseRequest request, CancellationToken cancellationToken)
    {
        BranchRebaseOutcome outcome = await RebaseAsync(request, cancellationToken);

        RebaseEpisode episode = request.Episode;
        await integrationEventDispatcher.DispatchAsync(
            [new BranchRebaseCompleted(episode.RepositoryId, episode.IssueNumber, episode.EnteredRebasePendingAt, outcome)],
            cancellationToken);
        await dbContext.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "Rebasing {Branch} for issue #{IssueNumber} of repository {RepositoryId}: {Outcome}.",
            request.Branch.Value,
            episode.IssueNumber,
            episode.RepositoryId.Value,
            outcome.GetType().Name);
    }

    private async Task<BranchRebaseOutcome> RebaseAsync(BranchRebaseRequest request, CancellationToken cancellationToken)
    {
        MonitoredRepositoryId repositoryId = request.Episode.RepositoryId;
        RepositoryDispatchInfo? dispatchInfo = await repositoryDispatchQueries.GetDispatchInfoAsync(repositoryId, cancellationToken);

        if (dispatchInfo?.AccountToken is not { Length: > 0 } gitPat)
        {
            return new BranchRebaseOutcome.PermissionDenied();
        }

        Result<CommitIdentity> identityResult = await runPublishingCommands.GetCommitIdentityAsync(repositoryId, cancellationToken);

        if (identityResult is not Result<CommitIdentity>.Success { Value: { } identity })
        {
            Error error = ((Result<CommitIdentity>.Failure)identityResult).Error;
            return new BranchRebaseOutcome.Transient($"Reading the account identity failed: {error.Message}");
        }

        WorkerResourceLimitsSnapshot limits = await settingsQueries.GetWorkerResourceLimitsAsync(cancellationToken);

        RebaseOutcome result = await publisher.RebaseAsync(
            new RebaseRequest(dispatchInfo.CloneUrl, gitPat, request.Branch, identity, limits),
            cancellationToken);

        return ToBranchRebaseOutcome(result);
    }

    // A refused or rejected token cannot succeed on a retry; every other failure may. An unreachable provider does not
    // pause its host here: pausing stays with the publishing and probing paths.
    private static BranchRebaseOutcome ToBranchRebaseOutcome(RebaseOutcome result) => result switch
    {
        RebaseOutcome.UpToDate => new BranchRebaseOutcome.UpToDate(),
        RebaseOutcome.Rebased rebased => new BranchRebaseOutcome.Rebased(rebased.Head),
        RebaseOutcome.Conflict => new BranchRebaseOutcome.Conflict(),
        RebaseOutcome.AlreadyUpstream => new BranchRebaseOutcome.AlreadyUpstream(),
        RebaseOutcome.StaleHead => new BranchRebaseOutcome.StaleHead(),
        RebaseOutcome.ForcePushProtected => new BranchRebaseOutcome.ForcePushProtected(),
        RebaseOutcome.NotFound => new BranchRebaseOutcome.NotFound(),
        RebaseOutcome.Failed { Kind: PublishFailureKind.Rejected or PublishFailureKind.Refused or PublishFailureKind.Permanent } =>
            new BranchRebaseOutcome.PermissionDenied(),
        RebaseOutcome.Failed failed => new BranchRebaseOutcome.Transient(failed.Reason),
        _ => throw new InvalidOperationException($"Unknown rebase outcome {result.GetType().Name}."),
    };
}
