using Foundry.Modules.Improvement.Contracts.Events;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Shared;

using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Workers.Features.Postmortems;

/// <summary>
/// Stores a requested postmortem until the dispatch order grants it a Worker Slot (<see cref="Dispatch.PostmortemSlotGrantedHandler"/>). A request for
/// a terminal entry already waiting is a no-op.
/// </summary>
[IntegrationEventHandlerIdentity("Workers.PostmortemRequested")]
internal sealed class PostmortemRequestedHandler(DbContext dbContext, TimeProvider timeProvider)
    : IIntegrationEventHandler<PostmortemRequested>
{
    public async Task HandleAsync(PostmortemRequested @event, CancellationToken cancellationToken)
    {
        bool known = await dbContext.Set<PendingPostmortem>()
            .AnyAsync(pending => pending.TransitionId == @event.TransitionId, cancellationToken);

        if (known)
        {
            return;
        }

        dbContext.Set<PendingPostmortem>().Add(
            PendingPostmortem.Request(@event.TransitionId, IssueId.From(@event.IssueId), timeProvider.GetUtcNow()));
        await dbContext.SaveChangesAsync(cancellationToken);
    }
}
