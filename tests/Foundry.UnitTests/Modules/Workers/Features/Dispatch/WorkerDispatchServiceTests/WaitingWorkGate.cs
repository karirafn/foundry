using System.Runtime.CompilerServices;

using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.ContainerSpec;
using Foundry.Modules.Workers.Features.Orchestration;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Dispatch.WorkerDispatchServiceTests;

public sealed class WaitingWorkGate : WorkerDispatchServiceTestBase
{
    public enum SelfImprovementWork
    {
        Postmortem,
        Vetting,
        Retrospective,
    }

    private readonly CapturingIntegrationEventDispatcher _dispatcher = new();

    private DispatchAndPublishTicker BuildService(
        bool hasQueuedIssue,
        bool selfImprovementEnabled = true,
        int maxConcurrent = 3,
        CapturingLogger? logger = null,
        StubDispatchQueueQueries? dispatchQueueQueries = null)
        => base.BuildService(
            new NullWorkerOrchestrator(),
            integrationEventDispatcher: _dispatcher,
            settingsQueries: new StubGlobalSettingsQueries(
                maxConcurrent: maxConcurrent,
                selfImprovementEnabled: selfImprovementEnabled),
            logger: logger,
            dispatchQueueQueries: dispatchQueueQueries ?? new StubDispatchQueueQueries(hasQueuedIssue));

    [Fact]
    public async Task WhenNothingWaits_WritesNoReservationAndPublishesNoCapacity()
    {
        // Arrange
        DispatchAndPublishTicker sut = BuildService(hasQueuedIssue: false);

        // Act
        await sut.ExecuteTickAsync(TestContext.Current.CancellationToken);

        // Assert
        _dispatcher.Captured.ShouldNotContain(e => e is WorkerCapacityAvailable);
        (await CountReservationsAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task WhenNothingWaits_LogsSkipAtDebug()
    {
        // Arrange
        CapturingLogger logger = new();
        DispatchAndPublishTicker sut = BuildService(hasQueuedIssue: false, logger: logger);

        // Act
        await sut.ExecuteTickAsync(TestContext.Current.CancellationToken);

        // Assert
        logger.Entries.ShouldContain(e =>
            e.Level == LogLevel.Debug && e.Message == "Dispatch skipped: no work waits for a slot.");
    }

    [Fact]
    public async Task WhenQueuedIssueWaits_ReservesOneSlotAndPublishesOneCapacity()
    {
        // Arrange
        DispatchAndPublishTicker sut = BuildService(hasQueuedIssue: true);

        // Act
        await sut.ExecuteTickAsync(TestContext.Current.CancellationToken);

        // Assert
        await ShouldHaveReservedOneSlotAsync();
    }

    [Theory]
    [InlineData(SelfImprovementWork.Postmortem)]
    [InlineData(SelfImprovementWork.Vetting)]
    [InlineData(SelfImprovementWork.Retrospective)]
    public async Task WhenOnlySelfImprovementWorkWaitsAndSelfImprovementOn_ReservesOneSlotAndPublishesOneCapacity(
        SelfImprovementWork work)
    {
        // Arrange
        await SeedAsync(work);
        DispatchAndPublishTicker sut = BuildService(hasQueuedIssue: false, selfImprovementEnabled: true);

        // Act
        await sut.ExecuteTickAsync(TestContext.Current.CancellationToken);

        // Assert
        await ShouldHaveReservedOneSlotAsync();
    }

    [Theory]
    [InlineData(SelfImprovementWork.Postmortem)]
    [InlineData(SelfImprovementWork.Vetting)]
    [InlineData(SelfImprovementWork.Retrospective)]
    public async Task WhenOnlySelfImprovementWorkWaitsAndSelfImprovementOff_ReservesNothing(SelfImprovementWork work)
    {
        // Arrange
        await SeedAsync(work);
        DispatchAndPublishTicker sut = BuildService(hasQueuedIssue: false, selfImprovementEnabled: false);

        // Act
        await sut.ExecuteTickAsync(TestContext.Current.CancellationToken);

        // Assert
        _dispatcher.Captured.ShouldNotContain(e => e is WorkerCapacityAvailable);
        (await CountReservationsAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task WhenOnlyVettingAlreadyServedByRun_ReservesNothing()
    {
        // Arrange
        PendingVetting served = PendingVetting.Request(Guid.NewGuid(), 1, Guid.NewGuid(), DateTimeOffset.UtcNow);
        served.Start(WorkerRunId.New());
        await SeedEntityAsync(served);
        DispatchAndPublishTicker sut = BuildService(hasQueuedIssue: false, selfImprovementEnabled: true);

        // Act
        await sut.ExecuteTickAsync(TestContext.Current.CancellationToken);

        // Assert
        _dispatcher.Captured.ShouldNotContain(e => e is WorkerCapacityAvailable);
        (await CountReservationsAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task WhenReservationOutstanding_DoesNotAskWhetherAnIssueWaits()
    {
        // Arrange
        await SeedEntityAsync(new DispatchReservationBuilder().Build());
        StubDispatchQueueQueries queue = new(hasCandidate: true);
        DispatchAndPublishTicker sut = BuildService(hasQueuedIssue: true, dispatchQueueQueries: queue);

        // Act
        await sut.ExecuteTickAsync(TestContext.Current.CancellationToken);

        // Assert
        queue.CallCount.ShouldBe(0);
    }

    [Fact]
    public async Task WhenEverySlotIsInUse_DoesNotAskWhetherAnIssueWaits()
    {
        // Arrange
        SeedActiveRun("container-full");
        StubDispatchQueueQueries queue = new(hasCandidate: true);
        DispatchAndPublishTicker sut = BuildService(hasQueuedIssue: true, maxConcurrent: 1, dispatchQueueQueries: queue);

        // Act
        await sut.ExecuteTickAsync(TestContext.Current.CancellationToken);

        // Assert
        queue.CallCount.ShouldBe(0);
    }

    private Task SeedAsync(SelfImprovementWork work) => work switch
    {
        SelfImprovementWork.Postmortem => SeedEntityAsync(
            PendingPostmortem.Request(Guid.NewGuid(), IssueId.New(), DateTimeOffset.UtcNow)),
        SelfImprovementWork.Vetting => SeedEntityAsync(
            PendingVetting.Request(Guid.NewGuid(), 1, Guid.NewGuid(), DateTimeOffset.UtcNow)),
        SelfImprovementWork.Retrospective => SeedEntityAsync(
            PendingRetrospective.Request(Guid.NewGuid(), DateTimeOffset.UtcNow)),
        _ => throw new ArgumentOutOfRangeException(nameof(work), work, null),
    };

    private async Task SeedEntityAsync<TEntity>(TEntity entity)
        where TEntity : class
    {
        await using FoundryDbContext db = CreateDbContext();
        db.Set<TEntity>().Add(entity);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private async Task<int> CountReservationsAsync()
    {
        await using FoundryDbContext db = CreateDbContext();
        return await db.Set<DispatchReservation>().CountAsync(TestContext.Current.CancellationToken);
    }

    private async Task ShouldHaveReservedOneSlotAsync()
    {
        WorkerCapacityAvailable published = _dispatcher.Captured
            .ShouldHaveSingleItem()
            .ShouldBeOfType<WorkerCapacityAvailable>();

        await using FoundryDbContext db = CreateDbContext();
        DispatchReservation reservation = await db.Set<DispatchReservation>()
            .SingleAsync(TestContext.Current.CancellationToken);
        reservation.Id.ShouldBe(published.WorkerRunId);
    }

    private sealed class NullWorkerOrchestrator : IWorkerOrchestrator
    {
        public Task<Result<ContainerId>> StartAsync(WorkerContainerSpec spec, CancellationToken cancellationToken)
            => Task.FromResult(Result<ContainerId>.Ok(ContainerId.From("default-container")));

        public Task EnsureCredentialVolumeAsync(CancellationToken cancellationToken)
            => Task.CompletedTask;

        public Task StopAndRemoveAsync(string containerId, CancellationToken cancellationToken)
            => Task.CompletedTask;

        public Task<WorkerStatusProbe> GetStatusAsync(string containerId, CancellationToken cancellationToken)
            => Task.FromResult<WorkerStatusProbe>(
                new WorkerStatusProbe.Available(new WorkerStatus(IsRunning: true, ExitCode: null, FinishedAt: null)));

        public async IAsyncEnumerable<string> StreamLogsAsync(
            string containerId,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.CompletedTask;
            yield break;
        }

        public Task<IReadOnlyList<(ContainerId ContainerId, WorkerRunId WorkerRunId)>> ListByLabelAsync(
            CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<(ContainerId, WorkerRunId)>>([]);

        public Task<string?> GetFullLogAsync(string containerId, CancellationToken cancellationToken)
            => Task.FromResult<string?>(null);

        public Task StopContainerAsync(string containerId, CancellationToken cancellationToken)
            => Task.CompletedTask;

        public Task RemoveContainerAsync(string containerId, CancellationToken cancellationToken)
            => Task.CompletedTask;

        public Task ReapOrphanedDataRootVolumesAsync(
            IReadOnlySet<WorkerRunId> activeRunIds,
            CancellationToken cancellationToken)
            => Task.CompletedTask;
    }
}
