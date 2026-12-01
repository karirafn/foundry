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

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Runs.WorkerRunQueriesTests;

public sealed class GetWorkerRunDetailAsync_KindAndCommit : IAsyncDisposable
{
    private const string Commit = "4012a6df0123456789abcdef0123456789abcdef";

    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;

    public GetWorkerRunDetailAsync_KindAndCommit()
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

    [Fact]
    public async Task ARunBegunFromAClaim_ShowsItsKindAndCommit()
    {
        // Arrange
        ClaimedIssueDispatch claim = new(
            IssueId.New(),
            WorkerRunId.New(),
            42,
            "Test Issue",
            "owner/repo",
            new Uri("https://github.com/owner/repo.git"),
            BranchName.From("feat/42-test-issue"),
            MonitoredRepositoryId.New(),
            new WorkerProvider.GitHub(),
            new DispatchContext.Revision("feat/42-test-issue", "https://github.com/owner/repo/pull/7", new RevisionTrigger.RebaseConflict()),
            "https://api.github.com/repos/owner/repo/issues/42");
        FailedRun failed = StartingRun.Begin(claim.IssueId, claim.WorkerRunId, claim: claim, foundryCommit: Commit)
            .Fail(new FailureReason.ContainerError("docker unreachable"));
        await SeedAsync(failed);

        // Act
        WorkerRunDetail detail = await GetDetailAsync(failed.Id);

        // Assert
        detail.ShouldSatisfyAllConditions(
            () => detail.Kind.ShouldBe("revision"),
            () => detail.FoundryCommit.ShouldBe(Commit));
    }

    [Fact]
    public async Task ARunWithoutAKindOrCommit_ShowsBothAsUnknown()
    {
        // Arrange
        FailedRun failed = StartingRun.Begin(IssueId.New(), WorkerRunId.New())
            .Fail(new FailureReason.ContainerError("docker unreachable"));
        await SeedAsync(failed);

        // Act
        WorkerRunDetail detail = await GetDetailAsync(failed.Id);

        // Assert
        detail.ShouldSatisfyAllConditions(
            () => detail.Kind.ShouldBeNull(),
            () => detail.FoundryCommit.ShouldBeNull());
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
