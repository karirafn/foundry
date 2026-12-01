using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Shared;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Modules.Workers.Runs.GetRunEndTimesTests;

public sealed class GetRunEndTimesAsync : IAsyncDisposable
{
    private readonly FoundryWebAppFactory _factory = new();

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _factory.DisposeAsync();
    }

    private async Task<IReadOnlyDictionary<Guid, DateTimeOffset>> QueryAsync(params Guid[] runIds)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        IWorkerRunQueries sut = scope.ServiceProvider.GetRequiredService<IWorkerRunQueries>();

        return await sut.GetRunEndTimesAsync(runIds, TestContext.Current.CancellationToken);
    }

    private async Task<TRun> SeedAsync<TRun>(Func<ActiveRun, TRun> end)
        where TRun : WorkerRun
    {
        // No endpoint creates worker runs, so they are seeded through the DbContext.
        using IServiceScope scope = _factory.Services.CreateScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();

        ActiveRun active = StartingRun.Begin(IssueId.New(), WorkerRunId.New()).Activate(
            ContainerId.From("container-end-time-test"),
            BranchName.From("feat/42-test"),
            MonitoredRepositoryId.New());
        TRun run = end(active);

        dbContext.Set<WorkerRun>().Add(run);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        return run;
    }

    [Fact]
    public async Task WhenRunCompleted_ReturnsItsCompletionTime()
    {
        // Arrange
        CompletedRun completed = await SeedAsync(active => active.Complete(0, BranchName.From("feat/42-test"), null));

        // Act
        IReadOnlyDictionary<Guid, DateTimeOffset> result = await QueryAsync(completed.Id.Value);

        // Assert
        result[completed.Id.Value].ShouldBe(completed.CompletedAt);
    }

    [Fact]
    public async Task WhenRunFailed_ReturnsItsFailureTime()
    {
        // Arrange
        FailedRun failed = await SeedAsync(active => active.Fail(new FailureReason.NonZeroExit(1), null));

        // Act
        IReadOnlyDictionary<Guid, DateTimeOffset> result = await QueryAsync(failed.Id.Value);

        // Assert
        result[failed.Id.Value].ShouldBe(failed.FailedAt);
    }

    [Fact]
    public async Task WhenRunIsStillActive_LeavesItOut()
    {
        // Arrange
        ActiveRun active = await SeedAsync(run => run);

        // Act
        IReadOnlyDictionary<Guid, DateTimeOffset> result = await QueryAsync(active.Id.Value);

        // Assert
        result.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenRunIsUnknown_LeavesItOut()
    {
        // Act
        IReadOnlyDictionary<Guid, DateTimeOffset> result = await QueryAsync(Guid.NewGuid());

        // Assert
        result.ShouldBeEmpty();
    }
}
