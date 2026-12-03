using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Workers.Domain.Events;
using Foundry.Modules.Workers.Features.Activity;
using Foundry.Shared;

using WorkerRunId = Foundry.Modules.Workers.Contracts.WorkerRunId;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Activity.AgentActivityRunTransitionHandlerTests;

public sealed class HandleAsync
{
    private readonly AgentActivityReconcileSignal _signal = new();

    [Fact]
    public async Task WhenARunStarts_SignalsTheFollower()
    {
        // Act
        await Dispatch(new WorkerRunStarted(WorkerRunId.New(), IssueId.New()));

        // Assert
        _signal.Reader.TryRead(out bool _).ShouldBeTrue();
    }

    [Fact]
    public async Task WhenARunCompletes_SignalsTheFollower()
    {
        // Act
        await Dispatch(new WorkerRunCompleted(WorkerRunId.New(), IssueId.New(), BranchName: null, PullRequestUrl: null));

        // Assert
        _signal.Reader.TryRead(out bool _).ShouldBeTrue();
    }

    [Fact]
    public async Task WhenARunFails_SignalsTheFollower()
    {
        // Act
        await Dispatch(new WorkerRunFailed(WorkerRunId.New(), IssueId.New(), "boom", "unknown", BranchName: null));

        // Assert
        _signal.Reader.TryRead(out bool _).ShouldBeTrue();
    }

    // Dispatched through the untyped entry point, as DomainEventDispatcher does.
    private Task Dispatch(IDomainEvent @event)
        => ((IDomainEventHandler)new AgentActivityRunTransitionHandler(_signal))
            .HandleAsync(@event, TestContext.Current.CancellationToken);
}
