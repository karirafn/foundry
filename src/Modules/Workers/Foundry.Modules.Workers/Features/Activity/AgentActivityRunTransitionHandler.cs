using Foundry.Modules.Workers.Domain.Events;
using Foundry.Shared;

namespace Foundry.Modules.Workers.Features.Activity;

/// <summary>Signals <see cref="AgentActivityFollowerService"/> when a run starts its container, completes or fails.</summary>
internal sealed class AgentActivityRunTransitionHandler(AgentActivityReconcileSignal signal)
    : IDomainEventHandler<WorkerRunStarted>,
      IDomainEventHandler<WorkerRunCompleted>,
      IDomainEventHandler<WorkerRunFailed>
{
    public Task HandleAsync(WorkerRunStarted @event, CancellationToken cancellationToken) => SignalAsync();

    public Task HandleAsync(WorkerRunCompleted @event, CancellationToken cancellationToken) => SignalAsync();

    public Task HandleAsync(WorkerRunFailed @event, CancellationToken cancellationToken) => SignalAsync();

    // Each generic interface supplies a default for the untyped entry point; this one resolves the three to one.
    Task IDomainEventHandler.HandleAsync(IDomainEvent @event, CancellationToken cancellationToken) => SignalAsync();

    private Task SignalAsync()
    {
        signal.Signal();
        return Task.CompletedTask;
    }
}
