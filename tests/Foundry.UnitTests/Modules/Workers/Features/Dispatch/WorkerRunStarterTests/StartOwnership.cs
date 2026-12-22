using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Dispatch;
using Foundry.Modules.Workers.Features.Publisher;
using Foundry.Modules.Workers.Features.Publisher.Audit;
using Foundry.Modules.Workers.Features.Publisher.HostProbe;
using Foundry.Modules.Workers.Features.Publisher.Prepare;
using Foundry.Modules.Workers.Features.Publisher.Publish;
using Foundry.Modules.Workers.Features.Publisher.Rebase;
using Foundry.UnitTests.Fakes.Workers;
using Foundry.UnitTests.Modules.Workers.Infrastructure.DockerDependencyScannerTests;
using Foundry.WebApi.Persistence;

using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Dispatch.WorkerRunStarterTests;

public sealed class StartOwnership
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private readonly ManualTimeProvider _clock = new(new DateTimeOffset(2026, 12, 4, 12, 0, 0, TimeSpan.Zero));

    [Fact]
    public async Task WhileARunsStartIsInFlight_TheRunIsOwned()
    {
        // Arrange
        ScriptedPublisher publisher = new();
        bool? ownedDuringPrepare = null;
        await using StarterTestHost host = new(publisher: publisher, timeProvider: _clock);
        publisher.Prepare = (request, _) =>
        {
            ownedDuringPrepare = host.Ownership.IsOwned(WorkerRunId.From(request.HandOff.OwnerId));
            return Task.CompletedTask;
        };
        await host.ClaimAsync(StarterTestHost.BuildEvent(), TestContext.Current.CancellationToken);

        // Act
        await host.Starter.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        ownedDuringPrepare.ShouldBe(true);
    }

    [Fact]
    public async Task WhenAStartSucceeds_TheRunIsReleased()
    {
        // Arrange
        await using StarterTestHost host = new(timeProvider: _clock);
        IssueClaimed @event = StarterTestHost.BuildEvent();
        await host.ClaimAsync(@event, TestContext.Current.CancellationToken);

        // Act
        await host.Starter.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        await using FoundryDbContext db = host.CreateDbContext();
        WorkerRun run = await db.Set<WorkerRun>().SingleAsync(TestContext.Current.CancellationToken);
        run.ShouldSatisfyAllConditions(
            () => run.ShouldBeOfType<ActiveRun>(),
            () => host.Ownership.IsOwned(@event.Dispatch.WorkerRunId).ShouldBeFalse());
    }

    [Fact]
    public async Task WhenAStartThrows_TheRunIsReleasedAndStaysStarting()
    {
        // Arrange
        ScriptedPublisher publisher = new()
        {
            Prepare = (_, _) => throw new InvalidOperationException("Prepare threw."),
        };
        await using StarterTestHost host = new(publisher: publisher, timeProvider: _clock);
        IssueClaimed @event = StarterTestHost.BuildEvent();
        await host.ClaimAsync(@event, TestContext.Current.CancellationToken);

        // Act
        await host.Starter.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        await using FoundryDbContext db = host.CreateDbContext();
        WorkerRun run = await db.Set<WorkerRun>().SingleAsync(TestContext.Current.CancellationToken);
        run.ShouldSatisfyAllConditions(
            () => run.ShouldBeOfType<StartingRun>(),
            () => host.Ownership.IsOwned(@event.Dispatch.WorkerRunId).ShouldBeFalse());
    }

    [Fact]
    public async Task WhenAStartReachesItsDeadline_ItIsCancelledAndTheRunIsReleased()
    {
        // Arrange
        ScriptedPublisher publisher = new() { Prepare = BlockUntilCancelled };
        await using StarterTestHost host = new(publisher: publisher, timeProvider: _clock);
        IssueClaimed @event = StarterTestHost.BuildEvent();
        await host.ClaimAsync(@event, TestContext.Current.CancellationToken);
        Task tick = host.Starter.TickForTest(TestContext.Current.CancellationToken);
        await publisher.Entered.Task.WaitAsync(Patience, TestContext.Current.CancellationToken);

        // Act
        _clock.Advance(WorkerRunStarter.StartDeadline);
        await tick.WaitAsync(Patience, TestContext.Current.CancellationToken);

        // Assert
        await using FoundryDbContext db = host.CreateDbContext();
        WorkerRun run = await db.Set<WorkerRun>().SingleAsync(TestContext.Current.CancellationToken);
        run.ShouldSatisfyAllConditions(
            () => run.ShouldBeOfType<StartingRun>(),
            () => host.Ownership.IsOwned(@event.Dispatch.WorkerRunId).ShouldBeFalse());
    }

    [Fact]
    public async Task BeforeItsDeadline_AStartStaysOwned()
    {
        // Arrange
        ScriptedPublisher publisher = new() { Prepare = BlockUntilCancelled };
        await using StarterTestHost host = new(publisher: publisher, timeProvider: _clock);
        IssueClaimed @event = StarterTestHost.BuildEvent();
        await host.ClaimAsync(@event, TestContext.Current.CancellationToken);
        Task tick = host.Starter.TickForTest(TestContext.Current.CancellationToken);
        await publisher.Entered.Task.WaitAsync(Patience, TestContext.Current.CancellationToken);

        // Act
        _clock.Advance(WorkerRunStarter.StartDeadline - TimeSpan.FromSeconds(1));

        // Assert
        bool owned = host.Ownership.IsOwned(@event.Dispatch.WorkerRunId);
        _clock.Advance(TimeSpan.FromSeconds(1));
        await tick.WaitAsync(Patience, TestContext.Current.CancellationToken);
        owned.ShouldBeTrue();
    }

    [Fact]
    public async Task WhenTheHostStopsDuringAStart_TheRunIsReleased()
    {
        // Arrange
        ScriptedPublisher publisher = new() { Prepare = BlockUntilCancelled };
        await using StarterTestHost host = new(publisher: publisher, timeProvider: _clock);
        IssueClaimed @event = StarterTestHost.BuildEvent();
        await host.ClaimAsync(@event, TestContext.Current.CancellationToken);
        using CancellationTokenSource stopping = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Task tick = host.Starter.TickForTest(stopping.Token);
        await publisher.Entered.Task.WaitAsync(Patience, TestContext.Current.CancellationToken);

        // Act
        await stopping.CancelAsync();
        await tick.WaitAsync(Patience, TestContext.Current.CancellationToken);

        // Assert
        host.Ownership.IsOwned(@event.Dispatch.WorkerRunId).ShouldBeFalse();
    }

    private static async Task BlockUntilCancelled(PrepareRequest request, CancellationToken cancellationToken) =>
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);

    /// <summary>Runs <see cref="Prepare"/> inside each prepare, then answers with a prepared base.</summary>
    private sealed class ScriptedPublisher : IPublisher
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Func<PrepareRequest, CancellationToken, Task> Prepare { get; set; } = (_, _) => Task.CompletedTask;

        public async Task<PrepareOutcome> PrepareAsync(PrepareRequest request, CancellationToken cancellationToken)
        {
            Entered.TrySetResult();
            await Prepare(request, cancellationToken);
            return new PrepareOutcome.Prepared(new RunBase(FakePublisher.DefaultBranchHead, null), null);
        }

        public Task<AuditPrepareOutcome> PrepareAuditAsync(AuditPrepareRequest request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<PublishResult> PublishAsync(PublishRequest request, CancellationToken cancellationToken) =>
            Task.FromResult<PublishResult>(new PublishResult.NothingToPublish());

        public Task<HostProbeOutcome> ProbeAsync(HostProbeRequest request, CancellationToken cancellationToken) =>
            Task.FromResult<HostProbeOutcome>(new HostProbeOutcome.Reachable());

        public Task<RebaseOutcome> RebaseAsync(RebaseRequest request, CancellationToken cancellationToken) =>
            Task.FromResult<RebaseOutcome>(new RebaseOutcome.UpToDate());

        public Task<Foundry.Modules.Workers.Features.Publisher.Restore.RestoreOutcome> RestoreAsync(
            Foundry.Modules.Workers.Features.Publisher.Restore.RestoreRequest request,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
