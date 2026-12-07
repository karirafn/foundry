using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Shared;
using Foundry.Shared.Infrastructure;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Modules.Workers.Persistence.WorkerRunStateConcurrencyTests;

// Two DbContext instances on one SQLite database: context A loads a state, context B replaces it,
// then A writes from the state it loaded.
public sealed class WhenAnotherWriterReplacedTheLoadedState : IAsyncDisposable
{
    private static readonly BranchName Branch = BranchName.From("feat/1510-race");

    private readonly FoundryWebAppFactory _factory = new();

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task ATransitionFromTheReplacedStateThrowsAndTheWinnersStateStands()
    {
        // Arrange
        StartingRun seeded = StartingRun.Begin(IssueId.New(), WorkerRunId.New());
        await AddAsync(seeded);

        using IServiceScope scopeA = _factory.Services.CreateScope();
        DbContext dbA = scopeA.ServiceProvider.GetRequiredService<DbContext>();
        StartingRun loadedByA = await dbA.Set<StartingRun>()
            .SingleAsync(r => r.Id == seeded.Id, TestContext.Current.CancellationToken);

        using (IServiceScope scopeB = _factory.Services.CreateScope())
        {
            DbContext dbB = scopeB.ServiceProvider.GetRequiredService<DbContext>();
            StartingRun loadedByB = await dbB.Set<StartingRun>()
                .SingleAsync(r => r.Id == seeded.Id, TestContext.Current.CancellationToken);
            await dbB.TransitionAsync(
                loadedByB,
                loadedByB.Fail(new FailureReason.StartInterrupted("The sweep failed the start.")),
                scopeB.ServiceProvider.GetRequiredService<IDomainEventDispatcher>(),
                TestContext.Current.CancellationToken);
        }

        // Act
        Exception? thrown = await Record.ExceptionAsync(() => dbA.TransitionAsync(
            loadedByA,
            loadedByA.Activate(ContainerId.From("container-race"), Branch, MonitoredRepositoryId.New()),
            scopeA.ServiceProvider.GetRequiredService<IDomainEventDispatcher>(),
            TestContext.Current.CancellationToken));

        // Assert
        thrown.ShouldBeOfType<DbUpdateConcurrencyException>();
        (await LoadAsync(seeded.Id)).ShouldBeOfType<FailedRun>();
    }

    [Fact]
    public async Task AnInPlaceSaveOfTheReplacedStateThrows()
    {
        // Arrange
        ActiveRun seeded = StartingRun.Begin(IssueId.New(), WorkerRunId.New())
            .Activate(ContainerId.From("container-in-place"), Branch, MonitoredRepositoryId.New());
        await AddAsync(seeded);

        using IServiceScope scopeA = _factory.Services.CreateScope();
        DbContext dbA = scopeA.ServiceProvider.GetRequiredService<DbContext>();
        ActiveRun loadedByA = await dbA.Set<ActiveRun>()
            .SingleAsync(r => r.Id == seeded.Id, TestContext.Current.CancellationToken);

        using (IServiceScope scopeB = _factory.Services.CreateScope())
        {
            DbContext dbB = scopeB.ServiceProvider.GetRequiredService<DbContext>();
            ActiveRun loadedByB = await dbB.Set<ActiveRun>()
                .SingleAsync(r => r.Id == seeded.Id, TestContext.Current.CancellationToken);
            await dbB.TransitionAsync(
                loadedByB,
                loadedByB.Fail(new FailureReason.TimedOut(), Branch),
                scopeB.ServiceProvider.GetRequiredService<IDomainEventDispatcher>(),
                TestContext.Current.CancellationToken);
        }

        loadedByA.RequestCancel(DateTimeOffset.UtcNow);

        // Act
        Exception? thrown = await Record.ExceptionAsync(
            () => dbA.SaveChangesAsync(TestContext.Current.CancellationToken));

        // Assert
        thrown.ShouldBeOfType<DbUpdateConcurrencyException>();
    }

    private async Task AddAsync(WorkerRun run)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        DbContext db = scope.ServiceProvider.GetRequiredService<DbContext>();
        db.Add(run);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private async Task<WorkerRun> LoadAsync(WorkerRunId id)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        DbContext db = scope.ServiceProvider.GetRequiredService<DbContext>();
        return await db.Set<WorkerRun>().SingleAsync(r => r.Id == id, TestContext.Current.CancellationToken);
    }
}
