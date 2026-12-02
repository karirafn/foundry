using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Modules.Workers.Runs.RunCommitQueriesTests;

public sealed class GetRunsCreatedBetweenAsync : IAsyncDisposable
{
    private const string Commit = "ca8061f07b5114e99b114023e6bf6e0b97a5ad06";

    private readonly FoundryWebAppFactory _factory = new();

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _factory.DisposeAsync();
    }

    private async Task<IReadOnlyList<RunFoundryCommit>> QueryAsync(DateTimeOffset after, DateTimeOffset before)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        IRunCommitQueries sut = scope.ServiceProvider.GetRequiredService<IRunCommitQueries>();

        return await sut.GetRunsCreatedBetweenAsync(after, before, TestContext.Current.CancellationToken);
    }

    private async Task<StartingRun> SeedAsync(string? foundryCommit)
    {
        // No endpoint creates worker runs, so they are seeded through the DbContext.
        using IServiceScope scope = _factory.Services.CreateScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();

        StartingRun run = StartingRun.Begin(IssueId.New(), WorkerRunId.New(), foundryCommit: foundryCommit);
        dbContext.Set<WorkerRun>().Add(run);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        return run;
    }

    [Fact]
    public async Task WhenRunsWereCreatedInTheWindow_ReturnsThemOldestFirstWithTheirCommits()
    {
        // Arrange
        StartingRun first = await SeedAsync(Commit);
        StartingRun second = await SeedAsync(foundryCommit: null);

        // Act
        IReadOnlyList<RunFoundryCommit> result = await QueryAsync(first.CreatedAt.AddSeconds(-1), second.CreatedAt.AddSeconds(1));

        // Assert
        result.ShouldBe(
        [
            new RunFoundryCommit(first.Id.Value, first.CreatedAt, Commit),
            new RunFoundryCommit(second.Id.Value, second.CreatedAt, null),
        ]);
    }

    [Fact]
    public async Task WhenARunWasCreatedOutsideTheWindow_LeavesItOut()
    {
        // Arrange
        StartingRun run = await SeedAsync(Commit);

        // Act
        IReadOnlyList<RunFoundryCommit> result = await QueryAsync(run.CreatedAt, run.CreatedAt.AddDays(1));

        // Assert
        result.ShouldBeEmpty();
    }
}
