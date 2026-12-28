using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Features.Webhooks.Nudges;
using Foundry.Modules.Workers.Contracts.Events;
using Foundry.Shared;

namespace Foundry.Modules.Monitoring.Features.Webhooks.Nudges.StateEntry;

/// <summary>
/// Nudges the checks and review passes of the issue whose Checks Run finished (ADR 0146): no provider delivery announces
/// Foundry's own verdict, so without it the gate would wait for the backstop poll. The checks pass reads the verdict of
/// an issue in checks-pending and the review pass a green rerun of an issue in review; each ignores an issue not in its
/// state. Nudges never change state, so redelivery only adds harmless, coalesced nudges.
/// </summary>
[IntegrationEventHandlerIdentity("Monitoring.ChecksRunFinished")]
internal sealed class ChecksRunFinishedHandler(WebhookNudgeQueue nudgeQueue)
    : IIntegrationEventHandler<ChecksRunFinished>
{
    public Task HandleAsync(ChecksRunFinished @event, CancellationToken cancellationToken)
    {
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.From(@event.RepositoryId);

        nudgeQueue.TryEnqueue(new Nudge(new NudgeKey(repositoryId, NudgePass.Checks, @event.IssueNumber)));
        nudgeQueue.TryEnqueue(new Nudge(new NudgeKey(repositoryId, NudgePass.Review, @event.IssueNumber)));

        return Task.CompletedTask;
    }
}
