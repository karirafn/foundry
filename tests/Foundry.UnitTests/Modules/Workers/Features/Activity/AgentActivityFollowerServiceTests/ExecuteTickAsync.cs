using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Activity;
using Foundry.Shared;
using Foundry.UnitTests.Fakes.Workers;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Activity.AgentActivityFollowerServiceTests;

public sealed class ExecuteTickAsync : IAsyncDisposable
{
    private const string BashToolUse =
        """2026-11-02T10:00:00.000000000Z {"type":"assistant","message":{"content":[{"type":"tool_use","id":"t1","name":"Bash","input":{"command":"dotnet test"}}]}}""";

    private static readonly TimeSpan ReconcileInterval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan FlushInterval = TimeSpan.FromSeconds(2);

    private readonly SqliteConnection _connection;
    private readonly AgentActivityStore _store = new();
    private readonly AgentActivityReconcileSignal _signal = new();
    private readonly SpyAgentActivityBroadcaster _broadcaster = new();
    private readonly MutableTimeProvider _time = new(new DateTimeOffset(2026, 11, 2, 12, 0, 0, TimeSpan.Zero));

    public ExecuteTickAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        using FoundryDbContext setup = CreateDbContext();
        setup.Database.EnsureCreated();
    }

    public async ValueTask DisposeAsync()
    {
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task WhenRunIsActive_FollowsItsLogAndBroadcastsTheProjection()
    {
        // Arrange
        ActiveRun run = SeedActiveRun();
        FakeWorkerOrchestrator orchestrator = new FakeWorkerOrchestrator().WithLogLines(BashToolUse);
        AgentActivityFollowerService sut = BuildService(orchestrator);

        // Act
        await TickUntilAsync(sut, () => _store.GetCurrent().Any(a => a.InFlightTool is not null));

        // Assert
        AgentActivity activity = _store.GetCurrent().ShouldHaveSingleItem();
        activity.WorkerRunId.ShouldBe(run.Id);
        activity.IssueId.ShouldBe(run.SubjectIssueId.Value);
        activity.InFlightTool.ShouldNotBeNull().Name.ShouldBe("Bash");
        _broadcaster.Activities.ShouldContain(activity);

        await sut.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task WhenARunWithNoIssueIsActive_BroadcastsItsProjectionWithNoIssue()
    {
        // Arrange
        ActiveRun retrospective = SeedActiveRetrospectiveRun();
        FakeWorkerOrchestrator orchestrator = new FakeWorkerOrchestrator().WithLogLines(BashToolUse);
        AgentActivityFollowerService sut = BuildService(orchestrator);

        // Act
        await TickUntilAsync(sut, () => _store.GetCurrent().Count > 0);

        // Assert
        AgentActivity activity = _store.GetCurrent().ShouldHaveSingleItem();
        activity.WorkerRunId.ShouldBe(retrospective.Id);
        activity.IssueId.ShouldBeNull();
        activity.Role.ShouldBe("retrospective");

        await sut.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task WhenARunWithNoIssueLeavesActiveRun_BroadcastsEndedWithNoIssue()
    {
        // Arrange
        ActiveRun retrospective = SeedActiveRetrospectiveRun();
        FakeWorkerOrchestrator orchestrator = new FakeWorkerOrchestrator().WithLogLines(BashToolUse);
        AgentActivityFollowerService sut = BuildService(orchestrator);
        await TickUntilAsync(sut, () => _store.GetCurrent().Count > 0);

        await using (FoundryDbContext db = CreateDbContext())
        {
            WorkerRun stored = await db.Set<WorkerRun>().SingleAsync(r => r.Id == retrospective.Id, TestContext.Current.CancellationToken);
            db.Set<WorkerRun>().Remove(stored);
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        _time.Advance(ReconcileInterval);

        // Act
        await sut.ExecuteTickAsync(CancellationToken.None);

        // Assert
        _broadcaster.Ended.ShouldHaveSingleItem().ShouldBe(new AgentActivityEnded(retrospective.Id, null));
    }

    [Fact]
    public async Task WhenProjectionIsUnchanged_DoesNotBroadcastAgain()
    {
        // Arrange
        SeedActiveRun();
        FakeWorkerOrchestrator orchestrator = new FakeWorkerOrchestrator().WithLogLines(BashToolUse);
        AgentActivityFollowerService sut = BuildService(orchestrator);
        await TickUntilAsync(sut, () => _broadcaster.Activities.Any(a => a.InFlightTool is not null));
        int broadcastsBefore = _broadcaster.Activities.Count;

        // Act
        await sut.ExecuteTickAsync(CancellationToken.None);

        // Assert
        _broadcaster.Activities.Count.ShouldBe(broadcastsBefore);

        await sut.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task WhenRunLeavesActiveRun_DisposesProjectionAndBroadcastsEnded()
    {
        // Arrange
        ActiveRun run = SeedActiveRun();
        FakeWorkerOrchestrator orchestrator = new FakeWorkerOrchestrator().WithLogLines(BashToolUse);
        AgentActivityFollowerService sut = BuildService(orchestrator);
        await TickUntilAsync(sut, () => _store.GetCurrent().Count > 0);

        await using (FoundryDbContext db = CreateDbContext())
        {
            WorkerRun stored = await db.Set<WorkerRun>().SingleAsync(r => r.Id == run.Id, TestContext.Current.CancellationToken);
            db.Set<WorkerRun>().Remove(stored);
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        _time.Advance(ReconcileInterval);

        // Act
        await sut.ExecuteTickAsync(CancellationToken.None);

        // Assert
        _store.GetCurrent().ShouldBeEmpty();
        _broadcaster.Ended.ShouldHaveSingleItem().ShouldBe(new AgentActivityEnded(run.Id, run.SubjectIssueId.Value));
    }

    [Fact]
    public async Task WhenLogStreamEndsNormally_DoesNotReattach()
    {
        // Arrange
        SeedActiveRun();
        FakeWorkerOrchestrator orchestrator = new FakeWorkerOrchestrator().WithLogLines(BashToolUse);
        AgentActivityFollowerService sut = BuildService(orchestrator);
        await TickUntilAsync(sut, () => _store.GetCurrent().Any(a => a.InFlightTool is not null));

        _time.Advance(ReconcileInterval);

        // Act
        await sut.ExecuteTickAsync(CancellationToken.None);

        // Assert
        orchestrator.StreamLogsCallCount.ShouldBe(1);

        await sut.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task WhenLogStreamFaults_ReattachesFromTheStartOnNextReconcile()
    {
        // Arrange
        SeedActiveRun();
        FakeWorkerOrchestrator orchestrator = new FakeWorkerOrchestrator()
            .WithLogLines(BashToolUse)
            .WithLogStreamFault(new IOException("daemon went away"));
        AgentActivityFollowerService sut = BuildService(orchestrator);

        // Act — each tick crosses the reconcile interval, so a faulted follower is re-attached.
        await TickUntilAsync(sut, () => orchestrator.StreamLogsCallCount >= 2, advanceEachTick: ReconcileInterval);

        // Assert
        orchestrator.StreamLogsCallCount.ShouldBeGreaterThanOrEqualTo(2);

        await sut.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task WhenRunIsStarting_StoresAndBroadcastsAnEmptySnapshotWithoutALogLine()
    {
        // Arrange
        StartingRun run = SeedStartingRun();
        FakeWorkerOrchestrator orchestrator = new();
        AgentActivityFollowerService sut = BuildService(orchestrator);

        // Act
        await sut.ExecuteTickAsync(CancellationToken.None);

        // Assert
        AgentActivity activity = _store.GetCurrent().ShouldHaveSingleItem();
        activity.ShouldSatisfyAllConditions(
            () => activity.WorkerRunId.ShouldBe(run.Id),
            () => activity.IssueId.ShouldBe(run.SubjectIssueId.Value),
            () => activity.Role.ShouldBe("implement"),
            () => activity.CreatedAt.ShouldBe(run.CreatedAt),
            () => activity.LastEventAt.ShouldBeNull(),
            () => activity.Tasks.ShouldBeEmpty(),
            () => activity.Subagents.ShouldBeEmpty(),
            () => activity.InFlightTool.ShouldBeNull(),
            () => _broadcaster.Activities.ShouldBe([activity]),
            () => orchestrator.StreamLogsCallCount.ShouldBe(0));

        await sut.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task WhenAStartingRunBecomesActive_FollowsItsLogWithoutEndingItsActivity()
    {
        // Arrange
        StartingRun starting = SeedStartingRun();
        FakeWorkerOrchestrator orchestrator = new FakeWorkerOrchestrator().WithLogLines(BashToolUse);
        AgentActivityFollowerService sut = BuildService(orchestrator);
        await sut.ExecuteTickAsync(CancellationToken.None);
        await ActivateAsync(starting.Id);
        _time.Advance(ReconcileInterval);

        // Act
        await TickUntilAsync(sut, () => _store.GetCurrent().Any(a => a.InFlightTool is not null));

        // Assert
        AgentActivity activity = _store.GetCurrent().ShouldHaveSingleItem();
        activity.ShouldSatisfyAllConditions(
            () => activity.WorkerRunId.ShouldBe(starting.Id),
            () => activity.CreatedAt.ShouldBe(starting.CreatedAt),
            () => activity.LastEventAt.ShouldNotBeNull(),
            () => _broadcaster.Ended.ShouldBeEmpty());

        await sut.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task WhenSignalledAfterARunIsClaimed_PublishesItWithinOneFlushInterval()
    {
        // Arrange
        AgentActivityFollowerService sut = BuildService(new FakeWorkerOrchestrator());
        await sut.ExecuteTickAsync(CancellationToken.None);
        StartingRun run = SeedStartingRun();
        _signal.Signal();
        _time.Advance(FlushInterval);

        // Act
        await sut.ExecuteTickAsync(CancellationToken.None);

        // Assert
        _store.GetCurrent().ShouldHaveSingleItem().WorkerRunId.ShouldBe(run.Id);

        await sut.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task WhenNotSignalledAfterARunIsClaimed_WaitsForTheReconcileInterval()
    {
        // Arrange
        AgentActivityFollowerService sut = BuildService(new FakeWorkerOrchestrator());
        await sut.ExecuteTickAsync(CancellationToken.None);
        SeedStartingRun();
        _time.Advance(FlushInterval);

        // Act
        await sut.ExecuteTickAsync(CancellationToken.None);

        // Assert
        _store.GetCurrent().ShouldBeEmpty();

        await sut.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task WhenSignalledAfterARunLeavesItsSlot_EndsItWithinOneFlushInterval()
    {
        // Arrange
        StartingRun run = SeedStartingRun();
        AgentActivityFollowerService sut = BuildService(new FakeWorkerOrchestrator());
        await sut.ExecuteTickAsync(CancellationToken.None);
        await RemoveAsync(run.Id);
        _signal.Signal();
        _time.Advance(FlushInterval);

        // Act
        await sut.ExecuteTickAsync(CancellationToken.None);

        // Assert
        _store.GetCurrent().ShouldBeEmpty();
        _broadcaster.Ended.ShouldHaveSingleItem().ShouldBe(new AgentActivityEnded(run.Id, run.SubjectIssueId.Value));
    }

    [Fact]
    public async Task WhenTheSignalArrivesBeforeTheRunIsCommitted_PublishesItOnTheNextTick()
    {
        // Arrange — the signalled reconcile reads before the run's save is visible
        AgentActivityFollowerService sut = BuildService(new FakeWorkerOrchestrator());
        await sut.ExecuteTickAsync(CancellationToken.None);
        _signal.Signal();
        _time.Advance(FlushInterval);
        await sut.ExecuteTickAsync(CancellationToken.None);
        StartingRun run = SeedStartingRun();
        _time.Advance(FlushInterval);

        // Act
        await sut.ExecuteTickAsync(CancellationToken.None);

        // Assert
        _store.GetCurrent().ShouldHaveSingleItem().WorkerRunId.ShouldBe(run.Id);

        await sut.StopAsync(CancellationToken.None);
    }

    private async Task TickUntilAsync(
        AgentActivityFollowerService sut,
        Func<bool> condition,
        TimeSpan? advanceEachTick = null)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(5);

        while (DateTime.UtcNow < deadline)
        {
            _time.Advance(advanceEachTick ?? TimeSpan.Zero);
            await sut.ExecuteTickAsync(CancellationToken.None);

            if (condition())
            {
                return;
            }

            await Task.Delay(10);
        }

        throw new TimeoutException("Condition was not met within 5 seconds.");
    }

    private StartingRun SeedStartingRun()
    {
        using FoundryDbContext db = CreateDbContext();
        StartingRun starting = StartingRun.Begin(IssueId.New(), WorkerRunId.New());
        db.Set<WorkerRun>().Add(starting);
        db.SaveChanges();
        return starting;
    }

    private async Task ActivateAsync(WorkerRunId id)
    {
        StartingRun starting;

        await using (FoundryDbContext read = CreateDbContext())
        {
            starting = await read.Set<StartingRun>().SingleAsync(r => r.Id == id, TestContext.Current.CancellationToken);
            read.Set<WorkerRun>().Remove(starting);
            await read.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using FoundryDbContext db = CreateDbContext();
        db.Set<WorkerRun>().Add(starting.Activate(
            ContainerId.From("container-123"),
            BranchName.From("feat/1-default"),
            MonitoredRepositoryId.New()));
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private async Task RemoveAsync(WorkerRunId id)
    {
        await using FoundryDbContext db = CreateDbContext();
        WorkerRun stored = await db.Set<WorkerRun>().SingleAsync(r => r.Id == id, TestContext.Current.CancellationToken);
        db.Set<WorkerRun>().Remove(stored);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private ActiveRun SeedActiveRetrospectiveRun()
    {
        using FoundryDbContext db = CreateDbContext();
        StartingRun starting = StartingRun.BeginWithoutIssue(
            Guid.NewGuid(),
            WorkerRunId.New(),
            WorkerRole.Retrospective,
            "foundry-worker:latest",
            new RunModel(demand: null, string.Empty, string.Empty),
            foundryCommit: null);
        ActiveRun activeRun = starting.Activate(ContainerId.From("container-audit"), branchName: null, monitoredRepositoryId: null);
        db.Set<WorkerRun>().Add(activeRun);
        db.SaveChanges();
        return activeRun;
    }

    private ActiveRun SeedActiveRun()
    {
        using FoundryDbContext db = CreateDbContext();
        StartingRun starting = StartingRun.Begin(IssueId.New(), WorkerRunId.New());
        ActiveRun activeRun = starting.Activate(
            ContainerId.From("container-123"),
            BranchName.From("feat/1-default"),
            MonitoredRepositoryId.New());
        db.Set<WorkerRun>().Add(activeRun);
        db.SaveChanges();
        return activeRun;
    }

    private FoundryDbContext CreateDbContext()
    {
        DbContextOptions<FoundryDbContext> options = new DbContextOptionsBuilder<FoundryDbContext>()
            .UseSqlite(_connection)
            .Options;
        return new FoundryDbContext(options);
    }

    private AgentActivityFollowerService BuildService(FakeWorkerOrchestrator orchestrator)
    {
        ServiceCollection services = new();
        services.AddScoped<DbContext>(_ => CreateDbContext());
        ServiceProvider provider = services.BuildServiceProvider();

        return new AgentActivityFollowerService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            orchestrator,
            _broadcaster,
            _store,
            _signal,
            _time,
            NullLogger<AgentActivityFollowerService>.Instance);
    }

    private sealed class SpyAgentActivityBroadcaster : IAgentActivityBroadcaster
    {
        public List<AgentActivity> Activities { get; } = [];

        public List<AgentActivityEnded> Ended { get; } = [];

        public Task BroadcastActivityAsync(AgentActivity activity, CancellationToken cancellationToken)
        {
            Activities.Add(activity);
            return Task.CompletedTask;
        }

        public Task BroadcastEndedAsync(AgentActivityEnded ended, CancellationToken cancellationToken)
        {
            Ended.Add(ended);
            return Task.CompletedTask;
        }
    }

    private sealed class MutableTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        private DateTimeOffset _utcNow = utcNow;

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public void Advance(TimeSpan by) => _utcNow += by;
    }
}
