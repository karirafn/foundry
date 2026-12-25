using Foundry.Modules.Issues.Contracts.Events;
using Foundry.Modules.Issues.Domain.Events;
using Foundry.Shared;

namespace Foundry.Modules.Issues.Features.StateChanges;

/// <summary>
/// Bridges the <see cref="IssueMarkReadyPending"/> domain event to the <see cref="IssueEnteredMarkReadyPending"/>
/// integration event, so Monitoring can nudge its mark-ready step (ADR 0120). The event is enqueued during
/// domain-event dispatch and harvested into the outbox on the trailing save.
/// </summary>
internal sealed class IssueMarkReadyPendingNudgeBridge(IIntegrationEventDispatcher integrationEventDispatcher)
    : IDomainEventHandler<IssueMarkReadyPending>
{
    public Task HandleAsync(IssueMarkReadyPending @event, CancellationToken cancellationToken)
        => integrationEventDispatcher.DispatchAsync(
            [new IssueEnteredMarkReadyPending(@event.MonitoredRepositoryId, @event.IssueNumber)],
            cancellationToken);
}
