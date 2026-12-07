using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Contracts.Events;
using Foundry.Modules.Workers.Features.Orchestration;
using Foundry.Shared;

namespace Foundry.Modules.Workers.Features.Runs;

/// <summary>
/// Removes an issue's screenshot volume once the issue completes, whether its pull request merged or its provider issue
/// closed: no review run of it follows. A failed issue keeps the volume, because a retry may still be reviewed. A volume
/// already gone counts as removed, so redelivery is a no-op; any other Docker failure throws, so the outbox retries.
/// </summary>
[IntegrationEventHandlerIdentity("Workers.IssueFinishedScreenshots")]
internal sealed class IssueFinishedScreenshotsHandler(IWorkerOrchestrator orchestrator) : IIntegrationEventHandler<IssueFinished>
{
    public async Task HandleAsync(IssueFinished @event, CancellationToken cancellationToken)
    {
        if (@event.Outcome != IssueFinished.CompletedOutcome)
        {
            return;
        }

        await orchestrator.RemoveScreenshotsVolumeAsync(new IssueId(@event.IssueId), cancellationToken);
    }
}
