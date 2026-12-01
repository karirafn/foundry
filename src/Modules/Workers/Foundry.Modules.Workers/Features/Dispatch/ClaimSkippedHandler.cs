using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Settings.Contracts.Queries;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Roles;
using Foundry.Shared;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Workers.Features.Dispatch;

/// <summary>
/// Handles an authorization that produced no claim (the Issues module published <see cref="ClaimSkipped"/>): the slot
/// goes to the oldest <see cref="PendingPostmortem"/>, so customer work keeps priority and a quiet queue drains
/// postmortems. With none waiting, the <see cref="DispatchReservation"/> is released. Idempotent: when no reservation
/// exists the handler is a no-op, covering redelivery and the case where the sweep already released it.
/// </summary>
[IntegrationEventHandlerIdentity("Workers.ClaimSkipped")]
internal sealed class ClaimSkippedHandler(
    DbContext dbContext,
    IFinishedIssueQueries finishedIssueQueries,
    IGlobalSettingsQueries settingsQueries,
    IWorkerRoleCatalogStore roleCatalog,
    WorkerRunStartSignal startSignal,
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
        List<PendingPostmortem> pending = await settingsQueries.GetSelfImprovementEnabledAsync(cancellationToken)
            ? await dbContext.Set<PendingPostmortem>().ToListAsync(cancellationToken)
            : [];

        while (pending.Count > 0)
        {
            PendingPostmortem oldest = pending.MinBy(p => p.RequestedAt)!;
            pending.Remove(oldest);
            dbContext.Set<PendingPostmortem>().Remove(oldest);

            if (await finishedIssueQueries.GetFinishedIssueAsync(oldest.IssueId, cancellationToken) is not { } finished)
            {
                logger.LogInformation(
                    "Dropped the postmortem for issue {IssueId}: the issue or its repository no longer exists.",
                    oldest.IssueId.Value);
                continue;
            }

            // The reservation delete, the pending row delete and the run insert commit in one save.
            dbContext.Set<WorkerRun>().Add(await BeginPostmortemAsync(finished, @event.WorkerRunId, cancellationToken));
            await dbContext.SaveChangesAsync(cancellationToken);
            startSignal.Signal();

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

    // The model comes from the role's setting, keyed by role, with no demand or effort (ADR 0095).
    private async Task<StartingRun> BeginPostmortemAsync(
        FinishedIssueDispatch finished,
        Contracts.WorkerRunId workerRunId,
        CancellationToken cancellationToken)
    {
        WorkerRole role = WorkerRole.Postmortem;
        string image = roleCatalog.Current?.Image.Reference ?? await settingsQueries.GetWorkerImageTagAsync(cancellationToken);
        WorkerRoleSettings? settings = await dbContext.Set<WorkerRoleSettings>()
            .AsNoTracking()
            .FirstOrDefaultAsync(candidate => candidate.Role == role, cancellationToken);

        return StartingRun.BeginForFinishedIssue(
            finished,
            workerRunId,
            role,
            image,
            new RunModel(demand: null, settings?.Model ?? string.Empty, string.Empty),
            FoundryCommit.Value);
    }
}
