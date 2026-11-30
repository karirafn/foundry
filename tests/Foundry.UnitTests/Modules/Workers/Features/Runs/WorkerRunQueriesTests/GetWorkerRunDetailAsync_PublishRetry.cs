using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Runs;
using Foundry.Shared;
using Foundry.UnitTests.Modules.Workers.Domain.Entities.States.PublishingRunTests;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Runs.WorkerRunQueriesTests;

public sealed class GetWorkerRunDetailAsync_PublishRetry : IAsyncDisposable
{
    private static readonly DateTimeOffset Now = PublishingRunFixture.ExitedAt.AddMinutes(1);

    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;

    public GetWorkerRunDetailAsync_PublishRetry()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        DbContextOptions<FoundryDbContext> options = new DbContextOptionsBuilder<FoundryDbContext>()
            .UseSqlite(_connection)
            .Options;

        _dbContext = new FoundryDbContext(options);
        _dbContext.Database.EnsureCreated();
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _dbContext.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Theory]
    [InlineData(PublishHeldBy.HostPaused, "host_paused")]
    [InlineData(PublishHeldBy.TokenUnusable, "token_unusable")]
    [InlineData(PublishHeldBy.WriteAccessRefused, "write_access_refused")]
    [InlineData(PublishHeldBy.WriteAccessDenied, "write_access_denied")]
    public async Task AHeldRun_ShowsTheCauseItIsHeldBy(PublishHeldBy cause, string expected)
    {
        // Arrange
        PublishFailedRun held = PublishingRunFixture.Publishing().Hold(cause, Now);
        await SeedAsync(held);

        // Act
        WorkerRunDetail detail = await GetDetailAsync(held.Id);

        // Assert
        detail.PublishRetry.ShouldNotBeNull().HeldBy.ShouldBe(expected);
    }

    [Fact]
    public async Task ARunRetryingATransientFailure_IsHeldByNothing()
    {
        // Arrange
        PublishFailedRun failed = PublishingRunFixture.Publishing().FailPublish("provider down", transient: true, Now);
        await SeedAsync(failed);

        // Act
        WorkerRunDetail detail = await GetDetailAsync(failed.Id);

        // Assert
        detail.PublishRetry.ShouldNotBeNull().HeldBy.ShouldBeNull();
    }

    private async Task SeedAsync(WorkerRun run)
    {
        _dbContext.Set<WorkerRun>().Add(run);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();
    }

    private async Task<WorkerRunDetail> GetDetailAsync(WorkerRunId id)
    {
        WorkerRunQueries sut = new(_dbContext);
        Result<WorkerRunDetail> result = await sut.GetWorkerRunDetailAsync(id.Value, TestContext.Current.CancellationToken);
        return result.ShouldBeOfType<Result<WorkerRunDetail>.Success>().Value;
    }
}
