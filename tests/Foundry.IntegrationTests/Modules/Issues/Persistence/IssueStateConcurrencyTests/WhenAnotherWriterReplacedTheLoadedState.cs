using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;
using Foundry.Shared.Infrastructure;
using Foundry.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Modules.Issues.Persistence.IssueStateConcurrencyTests;

// Two DbContext instances on one SQLite database: context A loads a state, context B replaces it,
// then A transitions from the state it loaded.
public sealed class WhenAnotherWriterReplacedTheLoadedState : IAsyncDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 12, 4, 9, 0, 0, TimeSpan.Zero);

    private readonly FoundryWebAppFactory _factory = new();

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task ATransitionFromTheReplacedStateThrowsAndTheWinnersStateStands()
    {
        // Arrange
        InProgressIssue seeded = new IssueBuilder()
            .WithTransitionedAt(Start)
            .WithWorkerRunId(WorkerRunId.New())
            .InProgress();
        using (IServiceScope seedScope = _factory.Services.CreateScope())
        {
            DbContext seedDb = seedScope.ServiceProvider.GetRequiredService<DbContext>();
            seedDb.Add(seeded);
            await seedDb.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        using IServiceScope scopeA = _factory.Services.CreateScope();
        DbContext dbA = scopeA.ServiceProvider.GetRequiredService<DbContext>();
        InProgressIssue loadedByA = await dbA.Set<InProgressIssue>()
            .SingleAsync(i => i.Id == seeded.Id, TestContext.Current.CancellationToken);

        using (IServiceScope scopeB = _factory.Services.CreateScope())
        {
            DbContext dbB = scopeB.ServiceProvider.GetRequiredService<DbContext>();
            InProgressIssue loadedByB = await dbB.Set<InProgressIssue>()
                .SingleAsync(i => i.Id == seeded.Id, TestContext.Current.CancellationToken);
            await dbB.TransitionAsync(
                loadedByB,
                loadedByB.MarkFailed("The run failed.", Start.AddMinutes(1), FailureCategory.NonZeroExit),
                scopeB.ServiceProvider.GetRequiredService<IDomainEventDispatcher>(),
                TestContext.Current.CancellationToken);
        }

        // Act
        Exception? thrown = await Record.ExceptionAsync(() => dbA.TransitionAsync(
            loadedByA,
            loadedByA.MarkUnchanged(Start.AddMinutes(2)),
            scopeA.ServiceProvider.GetRequiredService<IDomainEventDispatcher>(),
            TestContext.Current.CancellationToken));

        // Assert
        thrown.ShouldBeOfType<DbUpdateConcurrencyException>();
        using IServiceScope readScope = _factory.Services.CreateScope();
        Issue stored = await readScope.ServiceProvider.GetRequiredService<DbContext>().Set<Issue>()
            .SingleAsync(i => i.Id == seeded.Id, TestContext.Current.CancellationToken);
        stored.ShouldBeOfType<FailedIssue>();
    }
}
