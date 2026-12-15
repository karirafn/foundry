using Foundry.Modules.Improvement.Contracts.Events;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Shared;

using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Workers.Features.Vetting;

/// <summary>
/// Stores a requested vetting until a Worker Slot is free (<see cref="Dispatch.ClaimSkippedHandler"/>). A request for a
/// suggestion and round already waiting or running is a no-op.
/// </summary>
[IntegrationEventHandlerIdentity("Workers.SuggestionVettingRequested")]
internal sealed class SuggestionVettingRequestedHandler(DbContext dbContext, TimeProvider timeProvider)
    : IIntegrationEventHandler<SuggestionVettingRequested>
{
    public async Task HandleAsync(SuggestionVettingRequested @event, CancellationToken cancellationToken)
    {
        bool known = await dbContext.Set<PendingVetting>()
            .AnyAsync(pending => pending.SuggestionId == @event.SuggestionId && pending.Round == @event.Round, cancellationToken);

        if (known)
        {
            return;
        }

        dbContext.Set<PendingVetting>().Add(
            PendingVetting.Request(@event.SuggestionId, @event.Round, @event.VettingId, timeProvider.GetUtcNow()));
        await dbContext.SaveChangesAsync(cancellationToken);
    }
}
