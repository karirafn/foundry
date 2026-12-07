using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Dispatch;
using Foundry.Shared;
using Foundry.Shared.Infrastructure;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Dispatch.StaleStartingRunServiceTests;

public sealed class ConcurrentTransition : StaleStartingRunServiceTestBase
{
    private static readonly TimeSpan PastThreshold = StaleStartingRunService.StaleStartingRunThreshold + TimeSpan.FromMinutes(5);

    [Fact]
    public async Task WhenTheStarterActivatesTheRunFirst_TheActivationStandsAndNothingIsLogged()
    {
        // Arrange
        StartingRun starting = await SeedStaleStartingRunAsync(PastThreshold);
        ConcurrentWriterInterceptor starterActivates = new(async cancellationToken =>
        {
            await using FoundryDbContext winner = CreateDbContext();
            StartingRun loaded = await winner.Set<StartingRun>()
                .SingleAsync(r => r.Id == starting.Id, cancellationToken);
            await winner.TransitionAsync(
                loaded,
                loaded.Activate(ContainerId.From("container-winner"), BranchName.From("feat/1-race"), MonitoredRepositoryId.New()),
                new CapturingDomainEventDispatcher(),
                cancellationToken);
        });
        CapturingLogger<StaleStartingRunService> logger = new();
        StaleStartingRunService sut = BuildService(
            new OrchestratorStub(containers: []),
            concurrentWriter: starterActivates,
            logger: logger);

        // Act
        await sut.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        await using FoundryDbContext db = CreateDbContext();
        WorkerRun stored = await db.Set<WorkerRun>().SingleAsync(r => r.Id == starting.Id, TestContext.Current.CancellationToken);
        (stored.GetType(), logger.Entries.Count).ShouldBe((typeof(ActiveRun), 0));
    }
}
