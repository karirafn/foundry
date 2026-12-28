using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Modules.Settings.Contracts;
using Foundry.Modules.Settings.Contracts.Queries;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Events;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.ContainerSpec;
using Foundry.Modules.Workers.Features.Publisher;
using Foundry.Modules.Workers.Features.Publisher.Prepare;
using Foundry.Modules.Workers.Features.Roles;
using Foundry.Shared;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Workers.Features.Checks;

/// <summary>
/// Runs one attempt of a queued <see cref="ChecksRun"/>: the Publisher bundles the commit to the run's own Hand-off
/// volume, and the checks container runs the Checks Script from it. The attempt's Run Source Token is minted here and
/// only its hash is stored, while the run is running (ADR 0112). A finished run raises
/// <see cref="ChecksRunFinished"/> in the same save.
/// </summary>
internal sealed class ChecksRunExecution(
    DbContext dbContext,
    IRepositoryDispatchQueries repositoryDispatchQueries,
    IGlobalSettingsQueries settingsQueries,
    IWorkerRoleCatalogStore roleCatalog,
    IWorkerHostEntryResolver hostEntryResolver,
    IPublisher publisher,
    IChecksContainer container,
    IIntegrationEventDispatcher integrationEventDispatcher,
    TimeProvider timeProvider,
    ILogger<ChecksRunExecution> logger)
{
    public async Task RunAsync(ChecksRunId id, CancellationToken cancellationToken)
    {
        ChecksRun? run = await dbContext.Set<ChecksRun>().FirstOrDefaultAsync(r => r.Id == id, cancellationToken);

        if (run is not { Status: ChecksRunStatus.Queued })
        {
            return;
        }

        RunSourceToken sourceToken = RunSourceToken.Mint();
        run.Start(sourceToken.Hash, timeProvider.GetUtcNow());
        await dbContext.SaveChangesAsync(cancellationToken);

        ChecksAttempt attempt;
        try
        {
            attempt = await AttemptAsync(run, sourceToken, cancellationToken);
        }
        finally
        {
            await container.RemoveHandOffVolumeAsync(run.Id, CancellationToken.None);
        }

        DateTimeOffset endedAt = timeProvider.GetUtcNow();

        if (run.End(attempt.Result, attempt.LogTail, endedAt))
        {
            await integrationEventDispatcher.DispatchAsync(
                [new ChecksRunFinished(run.Id.Value, run.RepositoryId.Value, run.IssueNumber, run.HeadCommit.Value, attempt.Result, endedAt)],
                cancellationToken);
        }

        await dbContext.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "Checks run {ChecksRunId} of {HeadCommit} for issue #{IssueNumber} of repository {RepositoryId}: {Result}, {Status}.",
            run.Id.Value,
            run.HeadCommit.Value,
            run.IssueNumber,
            run.RepositoryId.Value,
            attempt.Result,
            run.Status);
    }

    private async Task<ChecksAttempt> AttemptAsync(ChecksRun run, RunSourceToken sourceToken, CancellationToken cancellationToken)
    {
        RepositoryDispatchInfo? dispatchInfo = await repositoryDispatchQueries.GetDispatchInfoAsync(run.RepositoryId, cancellationToken);

        if (dispatchInfo?.AccountToken is not { Length: > 0 } gitPat)
        {
            return BundleFailed("The repository has no account token to fetch the commit with.");
        }

        WorkerResourceLimitsSnapshot limits = await settingsQueries.GetWorkerResourceLimitsAsync(cancellationToken);

        PrepareOutcome prepared = await publisher.PrepareAsync(
            new PrepareRequest(
                HandOffVolume.ForChecksRun(run.Id),
                dispatchInfo.CloneUrl,
                gitPat,
                RunBranch: null,
                limits,
                new ReviewTarget(run.Branch, run.HeadCommit)),
            cancellationToken);

        if (prepared is PrepareOutcome.Failed failed)
        {
            return BundleFailed($"The Publisher could not bundle the commit: {failed.Reason.Summary}");
        }

        string imageTag = roleCatalog.Current?.Image.Reference ?? await settingsQueries.GetWorkerImageTagAsync(cancellationToken);

        return await container.RunAsync(
            new ChecksContainerRequest(
                run.Id,
                imageTag,
                run.HeadCommit,
                limits,
                await hostEntryResolver.ResolveAsync(cancellationToken),
                await repositoryDispatchQueries.GetWorkerNuGetConfigAsync(run.RepositoryId, sourceToken.Value, cancellationToken),
                sourceToken,
                await settingsQueries.GetNestedDockerEnabledAsync(cancellationToken)),
            cancellationToken);
    }

    private static ChecksAttempt BundleFailed(string detail) =>
        new(new ChecksRunResult.CouldNotRun(ChecksRunFault.BundleFailed), ChecksOutput.Tail(detail, []));
}
