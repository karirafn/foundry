using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Features;
using Foundry.Modules.Issues.Features.Claiming;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Features.IssuesModuleTests;

public sealed class GetMarkReadyPendingIssuesAsync : IAsyncDisposable
{
    private static readonly DateTimeOffset EnteredAt = new(2026, 12, 17, 14, 0, 0, TimeSpan.Zero);

    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;
    private readonly IIssueQueries _sut;
    private readonly MonitoredRepositoryId _repositoryId = MonitoredRepositoryId.New();

    public GetMarkReadyPendingIssuesAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        DbContextOptions<FoundryDbContext> options = new DbContextOptionsBuilder<FoundryDbContext>()
            .UseSqlite(_connection)
            .Options;

        _dbContext = new FoundryDbContext(options);
        _dbContext.Database.EnsureCreated();
        _sut = new IssueQueries(
            _dbContext,
            new NullRepositorySlugQueries(),
            new NullRepositoryEligibilityQuery(),
            new NullWorkerRunQueries(),
            new InFlightWorkerCountQuery(_dbContext, new NullWorkerRunQueries()),
            new NullGlobalSettingsQueries(),
            new NullMergeQueueQueries(),
            new NullReviewConflictQueries(),
            new NullRepositoryLifecycleSettingsQueries(),
            new StubPostmortemStatusQueries(),
            new StubPendingPostmortemQueries(),
            new StubRevertedFileRestoreQueries(),
            new NullChecksRunQueries(),
            new NullChecksRunQueries(),
            TimeProvider.System);
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _dbContext.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private static string PullRequestUrl(int number) => $"https://github.com/owner/repo/pull/{number + 100}";

    private static IssueBuilder Builder(int number, MonitoredRepositoryId repositoryId) =>
        new IssueBuilder()
            .WithMonitoredRepositoryId(repositoryId)
            .WithIssueNumber(number)
            .WithPullRequestUrl(PullRequestUrl(number))
            .WithTransitionedAt(EnteredAt);

    private void Seed(Issue issue)
    {
        _dbContext.Set<Issue>().Add(issue);
        _dbContext.SaveChanges();
        _dbContext.ChangeTracker.Clear();
    }

    [Fact]
    public async Task ReturnsTheRepositorysMarkReadyPendingIssuesWithTheirEpisodeAndLatch()
    {
        // Arrange
        MarkReadyPendingIssue marked = Builder(1, _repositoryId).MarkReadyPending();
        marked.RecordPullRequestMarkedReady(PullRequestUrl(1));
        Seed(marked);
        Seed(Builder(2, _repositoryId).MarkReadyPending());

        // Act
        IReadOnlyList<MarkReadyPendingIssueInfo> issues = await _sut.GetMarkReadyPendingIssuesAsync(
            _repositoryId,
            TestContext.Current.CancellationToken);

        // Assert
        issues.OrderBy(i => i.IssueNumber).ShouldBe(
        [
            new MarkReadyPendingIssueInfo(1, PullRequestUrl(1), EnteredAt, IsPullRequestMarkedReady: true),
            new MarkReadyPendingIssueInfo(2, PullRequestUrl(2), EnteredAt, IsPullRequestMarkedReady: false),
        ]);
    }

    [Fact]
    public async Task LeavesOutOtherStatesAndOtherRepositories()
    {
        // Arrange
        Seed(Builder(1, _repositoryId).Review());
        Seed(Builder(2, MonitoredRepositoryId.New()).MarkReadyPending());

        // Act
        IReadOnlyList<MarkReadyPendingIssueInfo> issues = await _sut.GetMarkReadyPendingIssuesAsync(
            _repositoryId,
            TestContext.Current.CancellationToken);

        // Assert
        issues.ShouldBeEmpty();
    }
}
