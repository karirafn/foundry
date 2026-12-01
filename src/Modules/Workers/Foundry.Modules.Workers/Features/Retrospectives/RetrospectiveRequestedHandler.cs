using Foundry.Modules.Improvement.Contracts.Events;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Shared;

using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Workers.Features.Retrospectives;

/// <summary>
/// Stores a requested retrospective until a Worker Slot is free (<see cref="Dispatch.ClaimSkippedHandler"/>). A request
/// for an audit already waiting is a no-op.
/// </summary>
[IntegrationEventHandlerIdentity("Workers.RetrospectiveRequested")]
internal sealed class RetrospectiveRequestedHandler(DbContext dbContext, TimeProvider timeProvider)
    : IIntegrationEventHandler<RetrospectiveRequested>
{
    public async Task HandleAsync(RetrospectiveRequested @event, CancellationToken cancellationToken)
    {
        bool known = await dbContext.Set<PendingRetrospective>()
            .AnyAsync(pending => pending.AuditId == @event.AuditId, cancellationToken)
            || await dbContext.Set<WorkerRun>().AnyAsync(run => run.AuditId == @event.AuditId, cancellationToken);

        if (known)
        {
            return;
        }

        dbContext.Set<PendingRetrospective>().Add(PendingRetrospective.Request(@event.AuditId, timeProvider.GetUtcNow()));
        await dbContext.SaveChangesAsync(cancellationToken);
    }
}
