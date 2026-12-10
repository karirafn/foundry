using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.Events;
using Foundry.Shared;

using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Monitoring.Features.Eligibility;

/// <summary>
/// Tells open dashboards that a repository's eligibility changed so its row is re-read. A pure SignalR
/// broadcast: there is no durable consumer, so it does not go through the outbox.
/// </summary>
internal sealed class RepositoryEligibilityBroadcastHandler(
    IRepositoryEligibilityBroadcaster broadcaster,
    ILogger<RepositoryEligibilityBroadcastHandler> logger)
    : IDomainEventHandler<RepositoryEligibilityChanged>
{
    public async Task HandleAsync(RepositoryEligibilityChanged @event, CancellationToken cancellationToken)
    {
        try
        {
            await broadcaster.RepositoryEligibilityChangedAsync(@event.RepositoryId, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The eligibility is already committed and must not fail over a notification: the page re-reads
            // the repository list on load and on reconnect.
            logger.LogWarning(ex, "Could not broadcast the eligibility change of repository {RepositoryId}.", @event.RepositoryId);
        }
    }
}
