using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Dispatch;
using Foundry.WebApi.Persistence;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Dispatch.StaleStartingRunServiceTests;

public sealed class OwnedStarts : StaleStartingRunServiceTestBase
{
    private static readonly TimeSpan PastThreshold = StaleStartingRunService.StaleStartingRunThreshold + TimeSpan.FromMinutes(5);

    [Fact]
    public async Task WhenAStaleStartIsOwned_TheRunStaysStarting()
    {
        // Arrange
        StartingRun starting = await SeedStaleStartingRunAsync(PastThreshold);
        StartingRunOwnership ownership = new();
        ownership.Own(starting.Id);
        StaleStartingRunService sut = BuildService(new OrchestratorStub(containers: []), ownership: ownership);

        // Act
        await sut.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        await using FoundryDbContext db = CreateDbContext();
        WorkerRun? run = await db.Set<WorkerRun>().FindAsync([starting.Id], TestContext.Current.CancellationToken);
        run.ShouldBeOfType<StartingRun>();
    }

    [Fact]
    public async Task WhenAStaleStartIsOwned_ItsContainerIsNotTouched()
    {
        // Arrange
        StartingRun starting = await SeedStaleStartingRunAsync(PastThreshold);
        StartingRunOwnership ownership = new();
        ownership.Own(starting.Id);
        OrchestratorStub orchestrator = new(containers: [(ContainerId.From("owned-container"), starting.Id)]);
        StaleStartingRunService sut = BuildService(orchestrator, ownership: ownership);

        // Act
        await sut.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        orchestrator.StopAndRemoveCallCount.ShouldBe(0);
    }

    [Fact]
    public async Task WhenAStaleStartWasReleased_TheRunIsFailed()
    {
        // Arrange — the starter owned the start, then it threw or hit its deadline
        StartingRun starting = await SeedStaleStartingRunAsync(PastThreshold);
        StartingRunOwnership ownership = new();
        ownership.Own(starting.Id);
        ownership.Release(starting.Id);
        StaleStartingRunService sut = BuildService(new OrchestratorStub(containers: []), ownership: ownership);

        // Act
        await sut.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        await using FoundryDbContext db = CreateDbContext();
        WorkerRun? run = await db.Set<WorkerRun>().FindAsync([starting.Id], TestContext.Current.CancellationToken);
        run.ShouldBeOfType<FailedRun>();
    }

    [Fact]
    public async Task WhenOnlyAnotherStartIsOwned_TheUnownedStaleRunIsFailed()
    {
        // Arrange
        StartingRun owned = await SeedStaleStartingRunAsync(PastThreshold);
        StartingRun unowned = await SeedStaleStartingRunAsync(PastThreshold);
        StartingRunOwnership ownership = new();
        ownership.Own(owned.Id);
        StaleStartingRunService sut = BuildService(new OrchestratorStub(containers: []), ownership: ownership);

        // Act
        await sut.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        await using FoundryDbContext db = CreateDbContext();
        WorkerRun? ownedRun = await db.Set<WorkerRun>().FindAsync([owned.Id], TestContext.Current.CancellationToken);
        WorkerRun? unownedRun = await db.Set<WorkerRun>().FindAsync([unowned.Id], TestContext.Current.CancellationToken);
        db.ShouldSatisfyAllConditions(
            () => ownedRun.ShouldBeOfType<StartingRun>(),
            () => unownedRun.ShouldBeOfType<FailedRun>());
    }
}
