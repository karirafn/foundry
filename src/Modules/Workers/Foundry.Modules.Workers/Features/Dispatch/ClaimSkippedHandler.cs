using Foundry.Modules.Improvement.Contracts.Queries;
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
/// Handles an authorization that produced no claim (the Issues module published <see cref="ClaimSkipped"/>): the slot
/// goes to the waiting <see cref="PendingRetrospective"/>, then to the oldest <see cref="PendingPostmortem"/>, so
/// customer work keeps priority and a quiet queue drains them. A request whose repository a dispatch gate holds keeps
/// waiting. With none startable, the <see cref="DispatchReservation"/> is released. Idempotent: when no reservation
/// exists the handler is a no-op, covering redelivery and the case where the sweep already released it.
/// </summary>
[IntegrationEventHandlerIdentity("Workers.ClaimSkipped")]
internal sealed class ClaimSkippedHandler(
    DbContext dbContext,
    IFinishedIssueQueries finishedIssueQueries,
    IGlobalSettingsQueries settingsQueries,
    IDispatchPauseQueries dispatchPauseQueries,
    IRepositoryEligibilityQuery repositoryEligibilityQuery,
    IRetrospectiveInputQueries retrospectiveInputQueries,
    IWorkerRoleCatalogStore roleCatalog,
    WorkerRunStartSignal startSignal,
    AgentActivityReconcileSignal activitySignal,
    IIntegrationEventDispatcher integrationEventDispatcher,
    TimeProvider timeProvider,
    ILogger<ClaimSkippedHandler> logger) : IIntegrationEventHandler<ClaimSkipped>
{
    public async Task HandleAsync(ClaimSkipped @event, CancellationToken cancellationToken)
    {
        DispatchReservation? reservation = await dbContext.Set<DispatchReservation>()
            .FindAsync([@event.WorkerRunId], cancellationToken);

        if (reservation is null)
        {
            logger.LogDebug(
                "No reservation found for worker run {WorkerRunId}; ClaimSkipped is a no-op.",
                @event.WorkerRunId);
            return;
        }

        dbContext.Set<DispatchReservation>().Remove(reservation);

        // With the switch off, waiting requests stay queued and start once the operator turns it back on.
        // SQLite cannot order by a DateTimeOffset column; the waiting list is short, so it is ordered here.
        bool selfImprovementEnabled = await settingsQueries.GetSelfImprovementEnabledAsync(cancellationToken);
        DispatchPauseState? pauseState = null;

        // An audit runs before waiting postmortems: at most one is open, and it ends its audit either way.
        PendingRetrospective? retrospective = selfImprovementEnabled
            ? await dbContext.Set<PendingRetrospective>().OrderBy(p => p.AuditId).FirstOrDefaultAsync(cancellationToken)
            : null;

        if (retrospective is not null)
        {
            pauseState = await dispatchPauseQueries.GetDispatchPauseStateAsync(cancellationToken);

            if (!await IsSourceHostPausedAsync(retrospective.AuditId, pauseState, cancellationToken))
            {
                dbContext.Set<PendingRetrospective>().Remove(retrospective);

                // The reservation delete, the pending row delete, the run insert and its claim event commit in one save.
                dbContext.Set<WorkerRun>().Add(await BeginRetrospectiveAsync(retrospective.AuditId, @event.WorkerRunId, cancellationToken));
                await integrationEventDispatcher.DispatchAsync(
                    [new RetrospectiveRunClaimed(retrospective.AuditId, @event.WorkerRunId, timeProvider.GetUtcNow())],
                    cancellationToken);
                await dbContext.SaveChangesAsync(cancellationToken);
                startSignal.Signal();
                activitySignal.Signal();

                logger.LogInformation(
                    "Started retrospective run {WorkerRunId} for audit {AuditId}.",
                    @event.WorkerRunId,
                    retrospective.AuditId);
                return;
            }

            logger.LogDebug(
                "Retrospective for audit {AuditId} keeps waiting: the host of its source repository is paused.",
                retrospective.AuditId);
        }

        List<PendingPostmortem> pending = selfImprovementEnabled
            ? await dbContext.Set<PendingPostmortem>().ToListAsync(cancellationToken)
            : [];

        while (pending.Count > 0)
        {
            PendingPostmortem oldest = pending.MinBy(p => p.RequestedAt)!;
            pending.Remove(oldest);

            if (await finishedIssueQueries.GetFinishedIssueAsync(oldest.IssueId, cancellationToken) is not { } finished)
            {
                dbContext.Set<PendingPostmortem>().Remove(oldest);

                // Enqueued now, so it commits in the same save as the removal.
                await integrationEventDispatcher.DispatchAsync(
                    [new PostmortemRequestDropped(oldest.IssueId.Value, oldest.TransitionId, timeProvider.GetUtcNow())],
                    cancellationToken);

                logger.LogInformation(
                    "Dropped the postmortem for issue {IssueId}: the issue or its repository no longer exists.",
                    oldest.IssueId.Value);
                continue;
            }

            pauseState ??= await dispatchPauseQueries.GetDispatchPauseStateAsync(cancellationToken);

            if (await IsHeldAsync(finished.MonitoredRepositoryId, pauseState, cancellationToken))
            {
                logger.LogDebug(
                    "Postmortem for issue {IssueId} keeps waiting: its repository is not eligible or is held by a dispatch pause.",
                    oldest.IssueId.Value);
                continue;
            }

            dbContext.Set<PendingPostmortem>().Remove(oldest);

            // The reservation delete, the pending row delete, the run insert and its claim event commit in one save.
            dbContext.Set<WorkerRun>().Add(await BeginPostmortemAsync(finished, @event.WorkerRunId, cancellationToken));
            await integrationEventDispatcher.DispatchAsync(
                [new PostmortemRunClaimed(finished.IssueId.Value, oldest.TransitionId, @event.WorkerRunId, timeProvider.GetUtcNow())],
                cancellationToken);
            await dbContext.SaveChangesAsync(cancellationToken);
            startSignal.Signal();
            activitySignal.Signal();

            logger.LogInformation(
                "Started postmortem run {WorkerRunId} for finished issue #{IssueNumber}.",
                @event.WorkerRunId,
                finished.IssueNumber);
            return;
        }

        await dbContext.SaveChangesAsync(cancellationToken);

        logger.LogDebug(
            "Released dispatch reservation for worker run {WorkerRunId} after ClaimSkipped.",
            @event.WorkerRunId);
    }

    // The same repository gates Issues applies to queued work (DispatchCandidateSelector): an ineligible repository, a
    // paused provider host, or a package-proxy pause for a repository that declares Package Sources holds the run, which
    // would otherwise fail Prepare after its waiting request was already spent.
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

    // Only a paused provider host holds an audit: its Publisher fetch would fail and spend the audit. An ineligible or
    // removed source repository does not, because the run then reads the packet only instead of waiting forever.
    private async Task<bool> IsSourceHostPausedAsync(
        Guid auditId,
        DispatchPauseState pauseState,
        CancellationToken cancellationToken)
    {
        if (pauseState.PausedHosts.Count == 0
            || await retrospectiveInputQueries.GetRetrospectiveInputAsync(auditId, cancellationToken) is not
                { Source: RetrospectiveSource.Repository source })
        {
            return false;
        }

        IReadOnlyList<EligibleRepository> eligible = await repositoryEligibilityQuery.GetEligibleRepositoriesAsync(
            [source.MonitoredRepositoryId],
            cancellationToken);

        return eligible is [EligibleRepository repository]
            && pauseState.PausedHosts.Any(
                paused => string.Equals(paused.Host, repository.Host, StringComparison.OrdinalIgnoreCase));
    }

    private async Task<StartingRun> BeginRetrospectiveAsync(
        Guid auditId,
        Contracts.WorkerRunId workerRunId,
        CancellationToken cancellationToken)
    {
        WorkerRole role = WorkerRole.Retrospective;

        return StartingRun.BeginWithoutIssue(
            auditId,
            workerRunId,
            role,
            await ImageAsync(cancellationToken),
            await RoleModelAsync(role, cancellationToken),
            FoundryCommit.Value);
    }

    private async Task<string> ImageAsync(CancellationToken cancellationToken) =>
        roleCatalog.Current?.Image.Reference ?? await settingsQueries.GetWorkerImageTagAsync(cancellationToken);

    // The model comes from the role's setting, keyed by role, with no demand or effort (ADR 0095).
    private async Task<RunModel> RoleModelAsync(WorkerRole role, CancellationToken cancellationToken)
    {
        WorkerRoleSettings? settings = await dbContext.Set<WorkerRoleSettings>()
            .AsNoTracking()
            .FirstOrDefaultAsync(candidate => candidate.Role == role, cancellationToken);

        return new RunModel(demand: null, settings?.Model ?? string.Empty, string.Empty);
    }

    private async Task<StartingRun> BeginPostmortemAsync(
        FinishedIssueDispatch finished,
        Contracts.WorkerRunId workerRunId,
        CancellationToken cancellationToken)
    {
        WorkerRole role = WorkerRole.Postmortem;

        return StartingRun.BeginForFinishedIssue(
            finished,
            workerRunId,
            role,
            await ImageAsync(cancellationToken),
            await RoleModelAsync(role, cancellationToken),
            FoundryCommit.Value);
    }
}
