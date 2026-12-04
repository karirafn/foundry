using Foundry.Modules.Improvement.Contracts.Events;
using Foundry.Modules.Issues.Contracts;
using Foundry.Shared;

namespace Foundry.Modules.Issues.Features.StateChanges;

/// <summary>
/// Broadcasts <c>IssueUpdated</c> when a finished issue's post-mortem record changes without a state change, so an open
/// issue pane and the board show the new Post-mortem step.
/// </summary>
[IntegrationEventHandlerIdentity("Issues.PostmortemStatusChangedBroadcast")]
internal sealed class PostmortemStatusChangedHandler(IssueStateChangedHandler stateChangedHandler)
    : IIntegrationEventHandler<PostmortemStatusChanged>
{
    public Task HandleAsync(PostmortemStatusChanged @event, CancellationToken cancellationToken) =>
        stateChangedHandler.BroadcastSummaryAsync(new IssueId(@event.IssueId), cancellationToken);
}
