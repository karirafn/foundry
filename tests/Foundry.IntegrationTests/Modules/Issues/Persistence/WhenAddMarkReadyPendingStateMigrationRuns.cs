using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Modules.Issues.Persistence;

/// <summary>
/// The AddMarkReadyPendingState migration only adds a check constraint, so every issue that existed before it loads
/// unchanged, and a mark-ready-pending issue persists after it. Issues are written, the migration is rolled back and
/// applied again over them. Runs locally against SQLite.
/// </summary>
public sealed class WhenAddMarkReadyPendingStateMigrationRuns : IAsyncLifetime, IAsyncDisposable
{
    private const string PreviousMigrationId = "20261217110000_AddIssueGateRevertedPaths";

    private readonly string _dbPath;
    private readonly MonitoredRepositoryId _repositoryId = MonitoredRepositoryId.New();
    private SqliteConnection _connection = null!;
    private FoundryDbContext _dbContext = null!;

    public WhenAddMarkReadyPendingStateMigrationRuns()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"mark-ready-pending-migration-{Guid.NewGuid():N}.db");
    }

    async ValueTask IAsyncLifetime.InitializeAsync()
    {
        _connection = new SqliteConnection($"Data Source={_dbPath}");
        await _connection.OpenAsync();

        DbContextOptions<FoundryDbContext> options = new DbContextOptionsBuilder<FoundryDbContext>()
            .UseSqlite(_connection, o => o.MigrationsAssembly("Foundry.WebApi"))
            .Options;

        _dbContext = new FoundryDbContext(options, DataProtectionProvider.Create("migration-test"));

        await _dbContext.Database.MigrateAsync(TestContext.Current.CancellationToken);
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _dbContext.DisposeAsync();
        await _connection.DisposeAsync();
        SqliteConnection.ClearAllPools();

        if (File.Exists(_dbPath))
        {
            File.Delete(_dbPath);
        }
    }

    private IssueBuilder Builder(int number) => new IssueBuilder()
        .WithMonitoredRepositoryId(_repositoryId)
        .WithIssueNumber(number)
        .WithBranchName($"feat/{number}-test")
        .WithPullRequestUrl($"https://github.com/owner/repo/pull/{number + 100}");

    [Fact]
    public async Task ExistingIssues_LoadUnchanged()
    {
        // Arrange
        ReviewIssue review = Builder(1).Review();
        MergePendingIssue mergePending = Builder(2).MergePending();
        _dbContext.Set<Issue>().AddRange(review, mergePending, Builder(3).Detected());
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();
        await _dbContext.Database.MigrateAsync(PreviousMigrationId, TestContext.Current.CancellationToken);

        // Act
        await _dbContext.Database.MigrateAsync(TestContext.Current.CancellationToken);

        // Assert
        List<Issue> issues = await _dbContext.Set<Issue>()
            .Where(i => i.MonitoredRepositoryId == _repositoryId)
            .OrderBy(i => i.IssueNumber)
            .ToListAsync(TestContext.Current.CancellationToken);
        issues.Select(i => i.GetType()).ShouldBe([typeof(ReviewIssue), typeof(MergePendingIssue), typeof(DetectedIssue)]);
        ReviewIssue reloaded = issues[0].ShouldBeOfType<ReviewIssue>();
        reloaded.ShouldSatisfyAllConditions(
            () => reloaded.BranchName.ShouldBe(review.BranchName),
            () => reloaded.PullRequestUrl.ShouldBe(review.PullRequestUrl),
            () => reloaded.FeedbackCutoffAt.ShouldBe(review.FeedbackCutoffAt),
            () => reloaded.WorkerRunId.ShouldBe(review.WorkerRunId));
    }

    [Fact]
    public async Task AMarkReadyPendingIssue_PersistsAndLoadsAsItsState()
    {
        // Arrange
        MarkReadyPendingIssue pending = Builder(4).MarkReadyPending();

        // Act
        _dbContext.Set<Issue>().Add(pending);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        Issue loaded = await _dbContext.Set<Issue>()
            .SingleAsync(i => i.MonitoredRepositoryId == _repositoryId, TestContext.Current.CancellationToken);
        MarkReadyPendingIssue reloaded = loaded.ShouldBeOfType<MarkReadyPendingIssue>();
        reloaded.PullRequestUrl.ShouldBe(pending.PullRequestUrl);
    }
}
