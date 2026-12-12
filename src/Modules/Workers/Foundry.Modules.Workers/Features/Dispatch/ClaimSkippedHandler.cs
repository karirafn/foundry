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
/// goes to the waiting <see cref="PendingRetrospective"/>, so an audit takes only a slot no issue and no post-mortem
/// claimed (post-mortems are ranked by the Issues dispatch order, ADR 0141). An audit whose source host is paused keeps
/// waiting. With none startable, the <see cref="DispatchReservation"/> is released. Idempotent: when no reservation
/// exists the handler is a no-op, covering redelivery and the case where the sweep already released it.
/// </summary>
[IntegrationEventHandlerIdentity("Workers.ClaimSkipped")]
internal sealed class ClaimSkippedHandler(
    DbContext dbContext,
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

        // With the switch off, a waiting request stays queued and starts once the operator turns it back on.
        bool selfImprovementEnabled = await settingsQueries.GetSelfImprovementEnabledAsync(cancellationToken);

        PendingRetrospective? retrospective = selfImprovementEnabled
            ? await dbContext.Set<PendingRetrospective>().OrderBy(p => p.AuditId).FirstOrDefaultAsync(cancellationToken)
            : null;

        if (retrospective is not null)
        {
            DispatchPauseState pauseState = await dispatchPauseQueries.GetDispatchPauseStateAsync(cancellationToken);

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

        await dbContext.SaveChangesAsync(cancellationToken);

        logger.LogDebug(
            "Released dispatch reservation for worker run {WorkerRunId} after ClaimSkipped.",
            @event.WorkerRunId);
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
}
