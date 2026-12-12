using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Modules.Settings.Contracts.Queries;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Activity;
using Foundry.Modules.Workers.Features.Roles;
using Foundry.Shared;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Workers.Features.Dispatch;

/// <summary>
/// Starts the post-mortem the Issues dispatch order gave the reserved slot to (<see cref="PostmortemSlotGranted"/>, ADR
/// 0141): the <see cref="DispatchReservation"/> and the <see cref="PendingPostmortem"/> row are removed and the run is
/// added in one save. A post-mortem that can no longer start releases the reservation instead and keeps waiting; one
/// whose finished issue is gone is dropped. Idempotent: a missing reservation or a missing waiting row starts nothing.
/// </summary>
[IntegrationEventHandlerIdentity("Workers.PostmortemSlotGranted")]
internal sealed class PostmortemSlotGrantedHandler(
    DbContext dbContext,
    IFinishedIssueQueries finishedIssueQueries,
    IGlobalSettingsQueries settingsQueries,
    IDispatchPauseQueries dispatchPauseQueries,
    IRepositoryEligibilityQuery repositoryEligibilityQuery,
    IWorkerRoleCatalogStore roleCatalog,
    WorkerRunStartSignal startSignal,
    AgentActivityReconcileSignal activitySignal,
    IIntegrationEventDispatcher integrationEventDispatcher,
    TimeProvider timeProvider,
    ILogger<PostmortemSlotGrantedHandler> logger) : IIntegrationEventHandler<PostmortemSlotGranted>
{
    public async Task HandleAsync(PostmortemSlotGranted @event, CancellationToken cancellationToken)
    {
        DispatchReservation? reservation = await dbContext.Set<DispatchReservation>()
            .FindAsync([@event.WorkerRunId], cancellationToken);

        if (reservation is null)
        {
            logger.LogDebug(
                "No reservation found for worker run {WorkerRunId}; PostmortemSlotGranted is a no-op.",
                @event.WorkerRunId);
            return;
        }

        dbContext.Set<DispatchReservation>().Remove(reservation);

        IssueId issueId = IssueId.From(@event.IssueId);

        // SQLite cannot order by a DateTimeOffset column; an issue has at most a few waiting rows, so they are ordered here.
        PendingPostmortem? pending = (await dbContext.Set<PendingPostmortem>()
                .Where(p => p.IssueId == issueId)
                .ToListAsync(cancellationToken))
            .MinBy(p => p.RequestedAt);

        if (pending is null)
        {
            await ReleaseAsync(@event, "no post-mortem is waiting for the issue", cancellationToken);
            return;
        }

        if (await finishedIssueQueries.GetFinishedIssueAsync(issueId, cancellationToken) is not { } finished)
        {
            dbContext.Set<PendingPostmortem>().Remove(pending);

            // Enqueued now, so it commits in the same save as the removal.
            await integrationEventDispatcher.DispatchAsync(
                [new PostmortemRequestDropped(pending.IssueId.Value, pending.TransitionId, timeProvider.GetUtcNow())],
                cancellationToken);

            logger.LogInformation(
                "Dropped the postmortem for issue {IssueId}: the issue or its repository no longer exists.",
                pending.IssueId.Value);
            await ReleaseAsync(@event, "the finished issue is gone", cancellationToken);
            return;
        }

        DispatchPauseState pauseState = await dispatchPauseQueries.GetDispatchPauseStateAsync(cancellationToken);

        if (await IsHeldAsync(finished.MonitoredRepositoryId, pauseState, cancellationToken))
        {
            logger.LogDebug(
                "Postmortem for issue {IssueId} keeps waiting: its repository is not eligible or is held by a dispatch pause.",
                pending.IssueId.Value);
            await ReleaseAsync(@event, "the post-mortem's repository is held", cancellationToken);
            return;
        }

        dbContext.Set<PendingPostmortem>().Remove(pending);

        // The reservation delete, the pending row delete, the run insert and its claim event commit in one save.
        dbContext.Set<WorkerRun>().Add(await BeginPostmortemAsync(finished, @event.WorkerRunId, cancellationToken));
        await integrationEventDispatcher.DispatchAsync(
            [new PostmortemRunClaimed(finished.IssueId.Value, pending.TransitionId, @event.WorkerRunId, timeProvider.GetUtcNow())],
            cancellationToken);
        await dbContext.SaveChangesAsync(cancellationToken);
        startSignal.Signal();
        activitySignal.Signal();

        logger.LogInformation(
            "Started postmortem run {WorkerRunId} for finished issue #{IssueNumber}.",
            @event.WorkerRunId,
            finished.IssueNumber);
    }

    private async Task ReleaseAsync(PostmortemSlotGranted @event, string reason, CancellationToken cancellationToken)
    {
        await dbContext.SaveChangesAsync(cancellationToken);

        logger.LogDebug(
            "Released dispatch reservation for worker run {WorkerRunId}: {Reason}.",
            @event.WorkerRunId,
            reason);
    }

    // The same repository gates Issues applies to queued work (DispatchCandidateSelector), re-read here because the grant
    // is delivered later: an ineligible repository, a paused provider host, or a package-proxy pause for a repository
    // that declares Package Sources holds the run, which would otherwise fail Prepare after its waiting row was spent.
    private async Task<bool> IsHeldAsync(
        MonitoredRepositoryId repositoryId,
        DispatchPauseState pauseState,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<EligibleRepository> eligible = await repositoryEligibilityQuery.GetEligibleRepositoriesAsync(
            [repositoryId.Value],
            cancellationToken);

        if (eligible is not [EligibleRepository repository])
        {
            return true;
        }

        bool onPausedHost = pauseState.PausedHosts.Any(
            paused => string.Equals(paused.Host, repository.Host, StringComparison.OrdinalIgnoreCase));

        return onPausedHost || (pauseState.PackageProxyPause is not null && repository.DeclaresPackageSources);
    }

    private async Task<StartingRun> BeginPostmortemAsync(
        FinishedIssueDispatch finished,
        Contracts.WorkerRunId workerRunId,
        CancellationToken cancellationToken)
    {
        WorkerRole role = WorkerRole.Postmortem;

        // The model comes from the role's setting, keyed by role, with no demand or effort (ADR 0095).
        WorkerRoleSettings? settings = await dbContext.Set<WorkerRoleSettings>()
            .AsNoTracking()
            .FirstOrDefaultAsync(candidate => candidate.Role == role, cancellationToken);

        return StartingRun.BeginForFinishedIssue(
            finished,
            workerRunId,
            role,
            roleCatalog.Current?.Image.Reference ?? await settingsQueries.GetWorkerImageTagAsync(cancellationToken),
            new RunModel(demand: null, settings?.Model ?? string.Empty, string.Empty),
            FoundryCommit.Value);
    }
}
