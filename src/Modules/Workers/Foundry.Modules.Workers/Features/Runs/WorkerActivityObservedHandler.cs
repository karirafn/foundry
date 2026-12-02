using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Events;
using Foundry.Shared;

namespace Foundry.Modules.Workers.Features.Runs;

internal sealed class WorkerActivityObservedHandler(IWorkerActivityBroadcaster broadcaster)
    : IDomainEventHandler<WorkerActivityObserved>
{
    public Task HandleAsync(WorkerActivityObserved @event, CancellationToken cancellationToken)
    {
        // The activity feed is keyed by issue; a run with no issue has no row to refresh.
        if (@event.IssueId is not { } issueId)
        {
            return Task.CompletedTask;
        }

        WorkerActivity activity = new(
            WorkerRunId: @event.WorkerRunId,
            IssueId: issueId.Value,
            LastActivityAt: @event.LastActivityAt);

        return broadcaster.BroadcastActivityAsync(activity, cancellationToken);
    }
}
