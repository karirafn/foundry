using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Runs;
using Foundry.Shared;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Runs.ContainerOutputRetentionServiceTests;

public sealed class TickAsync : IAsyncDisposable
{
    
    private readonly SqliteConnection _connection;
    private readonly SteppingTimeProvider _time = new(DateTimeOffset.UtcNow);

    public TickAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        using FoundryDbContext setup = CreateDbContext();
        setup.Database.EnsureCreated();
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _connection.DisposeAsync();
    }

    private FoundryDbContext CreateDbContext()
    {
        DbContextOptions<FoundryDbContext> options = new DbContextOptionsBuilder<FoundryDbContext>()
            .UseSqlite(_connection)
            .Options;
        return new FoundryDbContext(options);
    }

    private ContainerOutputRetentionService BuildService()
    {
        ServiceCollection services = new();
        services.AddScoped<DbContext>(_ => CreateDbContext());
        ServiceProvider provider = services.BuildServiceProvider();

        return new ContainerOutputRetentionService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            _time,
            NullLogger<ContainerOutputRetentionService>.Instance);
    }

    private async Task<(WorkerRunId Id, DateTimeOffset EndedAt)> SeedCompletedAsync(string? output = "raw tail")
    {
        await using FoundryDbContext db = CreateDbContext();
        CompletedRun run = StartingRun.Begin(IssueId.New(), WorkerRunId.New())
            .Activate(ContainerId.From("container-retention"), BranchName.From("feat/4-retention"), MonitoredRepositoryId.New())
            .Complete(exitCode: 0, branchName: BranchName.From("feat/4-retention"), pullRequestUrl: null, containerOutput: output);
        db.Set<WorkerRun>().Add(run);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return (run.Id, run.CompletedAt);
    }

    private async Task<(WorkerRunId Id, DateTimeOffset EndedAt)> SeedFailedAsync()
    {
        await using FoundryDbContext db = CreateDbContext();
        FailedRun run = StartingRun.Begin(IssueId.New(), WorkerRunId.New())
            .Activate(ContainerId.From("container-retention"), BranchName.From("feat/4-retention"), MonitoredRepositoryId.New())
            .Fail(new FailureReason.Cancelled(), null, containerOutput: "raw tail");
        db.Set<WorkerRun>().Add(run);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return (run.Id, run.FailedAt);
    }

    private async Task<WorkerRunId> SeedPublishingAsync()
    {
        await using FoundryDbContext db = CreateDbContext();
        PublishingRun run = StartingRun.Begin(IssueId.New(), WorkerRunId.New())
            .Activate(ContainerId.From("container-retention"), BranchName.From("feat/4-retention"), MonitoredRepositoryId.New())
            .BeginPublishing(
                new RunExit(0, OomKilled: false, RunStopReason.Exited, DateTimeOffset.UtcNow),
                containerOutput: "raw tail",
                RunVerdict.Done([]),
                new RunPullRequestText("Title", new RunPullRequestDescription(null, ["Body"], ["dotnet test: passed."], [], null)));
        db.Set<WorkerRun>().Add(run);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return run.Id;
    }

    private async Task<string?> OutputOfAsync(WorkerRunId id)
    {
        await using FoundryDbContext db = CreateDbContext();
        string? completed = await db.Set<CompletedRun>().Where(r => r.Id == id).Select(r => r.ContainerOutput).SingleOrDefaultAsync(TestContext.Current.CancellationToken);
        string? failed = await db.Set<FailedRun>().Where(r => r.Id == id).Select(r => r.ContainerOutput).SingleOrDefaultAsync(TestContext.Current.CancellationToken);
        string? unpublished = await db.Set<UnpublishedRun>().Where(r => r.Id == id).Select(r => r.ContainerOutput).SingleOrDefaultAsync(TestContext.Current.CancellationToken);
        return completed ?? failed ?? unpublished;
    }

    [Fact]
    public async Task WhenCompletedRunEndedPastRetention_ClearsOutputAndKeepsOtherColumns()
    {
        // Arrange
        (WorkerRunId id, DateTimeOffset endedAt) = await SeedCompletedAsync();
        _time.SetNow(endedAt + ContainerOutputRetentionService.RetentionPeriod + TimeSpan.FromMinutes(1));
        ContainerOutputRetentionService sut = BuildService();

        // Act
        await sut.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        await using FoundryDbContext db = CreateDbContext();
        CompletedRun run = await db.Set<CompletedRun>().SingleAsync(r => r.Id == id, TestContext.Current.CancellationToken);
        run.ShouldSatisfyAllConditions(
            () => run.ContainerOutput.ShouldBeNull(),
            () => run.CompletedAt.ShouldBe(endedAt),
            () => run.BranchName.ShouldBe(BranchName.From("feat/4-retention")));
    }

    [Fact]
    public async Task WhenFailedRunEndedPastRetention_ClearsOutput()
    {
        // Arrange
        (WorkerRunId id, DateTimeOffset endedAt) = await SeedFailedAsync();
        _time.SetNow(endedAt + ContainerOutputRetentionService.RetentionPeriod + TimeSpan.FromMinutes(1));
        ContainerOutputRetentionService sut = BuildService();

        // Act
        await sut.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        (await OutputOfAsync(id)).ShouldBeNull();
    }

    [Fact]
    public async Task WhenRunEndedExactlyAtRetention_KeepsOutput()
    {
        // Arrange
        (WorkerRunId id, DateTimeOffset endedAt) = await SeedCompletedAsync();
        _time.SetNow(endedAt + ContainerOutputRetentionService.RetentionPeriod);
        ContainerOutputRetentionService sut = BuildService();

        // Act
        await sut.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        (await OutputOfAsync(id)).ShouldBe("raw tail");
    }

    [Fact]
    public async Task WhenRunIsWaitingToBePublished_KeepsOutputHoweverOld()
    {
        // Arrange
        WorkerRunId id = await SeedPublishingAsync();
        _time.SetNow(DateTimeOffset.UtcNow + TimeSpan.FromDays(365));
        ContainerOutputRetentionService sut = BuildService();

        // Act
        await sut.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        (await OutputOfAsync(id)).ShouldBe("raw tail");
    }

    [Fact]
    public async Task WhenBatchIsFull_NextTickSweepsAgainImmediately()
    {
        // Arrange
        for (int i = 0; i < ContainerOutputRetentionService.ClearBatchSize + 1; i++)
        {
            await SeedCompletedAsync();
        }

        _time.SetNow(DateTimeOffset.UtcNow + ContainerOutputRetentionService.RetentionPeriod + TimeSpan.FromDays(1));
        ContainerOutputRetentionService sut = BuildService();
        await sut.TickForTest(TestContext.Current.CancellationToken);
        int afterFirstTick = await CountWithOutputAsync();

        // Act
        await sut.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        int afterSecondTick = await CountWithOutputAsync();
        afterFirstTick.ShouldSatisfyAllConditions(
            () => afterFirstTick.ShouldBe(1),
            () => afterSecondTick.ShouldBe(0));
    }

    [Fact]
    public async Task WhenBatchIsUnderfull_NextTickWithinTheSweepIntervalSkips()
    {
        // Arrange
        (_, DateTimeOffset endedAt) = await SeedCompletedAsync();
        _time.SetNow(endedAt + ContainerOutputRetentionService.RetentionPeriod - TimeSpan.FromMinutes(30));
        ContainerOutputRetentionService sut = BuildService();
        await sut.TickForTest(TestContext.Current.CancellationToken);
        _time.SetNow(endedAt + ContainerOutputRetentionService.RetentionPeriod + TimeSpan.FromMinutes(1));

        // Act
        await sut.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        (await CountWithOutputAsync()).ShouldBe(1);
    }

    private async Task<int> CountWithOutputAsync()
    {
        await using FoundryDbContext db = CreateDbContext();
        return await db.Set<CompletedRun>().CountAsync(r => r.ContainerOutput != null, TestContext.Current.CancellationToken);
    }

    private sealed class SteppingTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public void SetNow(DateTimeOffset now) => _now = now;

        public override DateTimeOffset GetUtcNow() => _now;
    }
}
