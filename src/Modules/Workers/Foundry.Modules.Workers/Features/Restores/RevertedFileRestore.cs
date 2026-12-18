using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Commands;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Modules.Settings.Contracts;
using Foundry.Modules.Settings.Contracts.Queries;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Events;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Features.Publisher;
using Foundry.Modules.Workers.Features.Publisher.Restore;
using Foundry.Shared;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Workers.Features.Restores;

/// <summary>
/// Runs one <see cref="PendingRestore"/> through the Publisher's restore mode, stores the outcome on it and raises
/// <see cref="RevertedFilesRestoreCompleted"/> in the same save. The token, identity and limits are resolved here, as
/// Publish resolves them, so no request or event carries the token.
/// </summary>
internal sealed class RevertedFileRestore(
    IRepositoryDispatchQueries repositoryDispatchQueries,
    IRunPublishingCommands runPublishingCommands,
    IGlobalSettingsQueries settingsQueries,
    IPublisher publisher,
    IIntegrationEventDispatcher integrationEventDispatcher,
    DbContext dbContext,
    TimeProvider timeProvider,
    ILogger<RevertedFileRestore> logger)
{
    public async Task RunAsync(RevertedFileRestoreId id, CancellationToken cancellationToken)
    {
        PendingRestore? restore = await dbContext.Set<PendingRestore>().FirstOrDefaultAsync(p => p.Id == id, cancellationToken);

        if (restore is not { Status: PendingRestoreStatus.Pending })
        {
            return;
        }

        RevertedFilesRestoreOutcome outcome = await RestoreAsync(restore, cancellationToken);

        restore.Complete(outcome, timeProvider.GetUtcNow());
        await integrationEventDispatcher.DispatchAsync(
            [new RevertedFilesRestoreCompleted(restore.RepositoryId, restore.IssueNumber, outcome)],
            cancellationToken);
        await dbContext.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "Restoring {Files} reverted file(s) on {Branch} for issue #{IssueNumber} of repository {RepositoryId}: {Outcome}.",
            restore.Files.Count,
            restore.Branch.Value,
            restore.IssueNumber,
            restore.RepositoryId.Value,
            outcome.GetType().Name);
    }

    private async Task<RevertedFilesRestoreOutcome> RestoreAsync(PendingRestore restore, CancellationToken cancellationToken)
    {
        MonitoredRepositoryId repositoryId = restore.RepositoryId;
        RepositoryDispatchInfo? dispatchInfo = await repositoryDispatchQueries.GetDispatchInfoAsync(repositoryId, cancellationToken);

        if (dispatchInfo?.AccountToken is not { Length: > 0 } gitPat)
        {
            return new RevertedFilesRestoreOutcome.Failed("The repository has no account token to push with.");
        }

        Result<CommitIdentity> identityResult = await runPublishingCommands.GetCommitIdentityAsync(repositoryId, cancellationToken);

        if (identityResult is not Result<CommitIdentity>.Success { Value: { } identity })
        {
            Error error = ((Result<CommitIdentity>.Failure)identityResult).Error;
            return new RevertedFilesRestoreOutcome.Failed($"Reading the account identity failed: {error.Message}");
        }

        WorkerResourceLimitsSnapshot limits = await settingsQueries.GetWorkerResourceLimitsAsync(cancellationToken);

        RestoreOutcome result = await publisher.RestoreAsync(
            new RestoreRequest(
                dispatchInfo.CloneUrl,
                gitPat,
                restore.Branch,
                restore.ExpectedHead,
                identity,
                restore.Files,
                limits),
            cancellationToken);

        return result switch
        {
            RestoreOutcome.Pushed pushed => new RevertedFilesRestoreOutcome.Pushed(pushed.Head, pushed.Files),
            RestoreOutcome.Refused refused => new RevertedFilesRestoreOutcome.Refused(refused.Reasons),
            RestoreOutcome.Failed failed => new RevertedFilesRestoreOutcome.Failed(failed.Detail),
            _ => throw new InvalidOperationException($"Unknown restore outcome {result.GetType().Name}."),
        };
    }
}
