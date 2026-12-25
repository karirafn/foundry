using Foundry.Modules.Issues.Contracts.Events;
using Foundry.Shared;

namespace Foundry.Modules.Monitoring.Features.Webhooks.Nudges.StateEntry;

/// <summary>
/// Nudges the mark-ready step for an issue that entered mark-ready-pending (ADR 0120), so its pull request is marked
/// ready straight away rather than on the next scheduled poll. Nudges never change state, so redelivery only adds a
/// harmless, coalesced nudge; the scheduled poll is the backstop when the nudge is lost (e.g. a restart).
/// </summary>
[IntegrationEventHandlerIdentity("Monitoring.IssueEnteredMarkReadyPending")]
internal sealed class IssueEnteredMarkReadyPendingHandler(WebhookNudgeQueue nudgeQueue)
    : IIntegrationEventHandler<IssueEnteredMarkReadyPending>
{
    public Task HandleAsync(IssueEnteredMarkReadyPending @event, CancellationToken cancellationToken)
    {
        nudgeQueue.TryEnqueue(new Nudge(new NudgeKey(@event.RepositoryId, NudgePass.MarkReady, @event.IssueNumber)));
        return Task.CompletedTask;
    }
}
