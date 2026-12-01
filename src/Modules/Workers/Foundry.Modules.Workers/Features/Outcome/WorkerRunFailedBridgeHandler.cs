using Foundry.Modules.Workers.Domain.Events;
using Foundry.Shared;

using RetrospectiveRunFailed = Foundry.Modules.Workers.Contracts.RetrospectiveRunFailed;
using WorkerRunFailedIntegration = Foundry.Modules.Workers.Contracts.WorkerRunFailed;

namespace Foundry.Modules.Workers.Features.Outcome;

/// <summary>
/// Reports a failed run to its issue. A run of a role that does not claim its issue (the postmortem) never moves it:
/// its failure is only counted in the metrics. A run with no issue (the retrospective) ends its audit instead.
/// </summary>
internal sealed class WorkerRunFailedBridgeHandler(IIntegrationEventDispatcher integrationEventDispatcher, TimeProvider timeProvider)
    : IDomainEventHandler<WorkerRunFailed>
{
    public Task HandleAsync(WorkerRunFailed @event, CancellationToken cancellationToken)
    {
        if (@event.AuditId is { } auditId)
        {
            return integrationEventDispatcher.DispatchAsync(
                [new RetrospectiveRunFailed(auditId, @event.WorkerRunId, @event.Category, @event.ReasonDescription, timeProvider.GetUtcNow())],
                cancellationToken);
        }

        if (!@event.ClaimsIssue || @event.IssueId is not { } issueId)
        {
            return Task.CompletedTask;
        }

        WorkerRunFailedIntegration integrationEvent = new(
            @event.WorkerRunId,
            issueId.Value,
            @event.ReasonDescription,
            @event.Category,
            @event.BranchName);

        return integrationEventDispatcher.DispatchAsync([integrationEvent], cancellationToken);
    }
}
