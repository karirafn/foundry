using Foundry.Modules.Workers.Domain.Events;
using Foundry.Shared;

using WorkerRunFailedIntegration = Foundry.Modules.Workers.Contracts.WorkerRunFailed;

namespace Foundry.Modules.Workers.Features.Outcome;

/// <summary>
/// Reports a failed run to its issue. A run of a role that does not claim its issue (the postmortem) never moves it:
/// its failure is only counted in the metrics.
/// </summary>
internal sealed class WorkerRunFailedBridgeHandler(IIntegrationEventDispatcher integrationEventDispatcher)
    : IDomainEventHandler<WorkerRunFailed>
{
    public Task HandleAsync(WorkerRunFailed @event, CancellationToken cancellationToken)
    {
        if (!@event.ClaimsIssue)
        {
            return Task.CompletedTask;
        }

        WorkerRunFailedIntegration integrationEvent = new(
            @event.WorkerRunId,
            @event.IssueId.Value,
            @event.ReasonDescription,
            @event.Category,
            @event.BranchName);

        return integrationEventDispatcher.DispatchAsync([integrationEvent], cancellationToken);
    }
}
