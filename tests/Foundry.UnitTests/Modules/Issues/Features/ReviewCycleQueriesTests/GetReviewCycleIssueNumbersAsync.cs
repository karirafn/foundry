using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Features;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Features.ReviewCycleQueriesTests;

/// <summary>
/// The review cycle a conflict-fix slot holder keeps its slot in: review and every state its own fix passes through on
/// the way back to review.
/// </summary>
public sealed class GetReviewCycleIssueNumbersAsync : IAsyncDisposable
{
    private static readonly MonitoredRepositoryId RepositoryId = MonitoredRepositoryId.New();

    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;
    private readonly ReviewCycleQueries _sut;

    public GetReviewCycleIssueNumbersAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();
        _dbContext = new FoundryDbContext(
            new DbContextOptionsBuilder<FoundryDbContext>().UseSqlite(_connection).Options);
        _dbContext.Database.EnsureCreated();
        _sut = new ReviewCycleQueries(_dbContext);
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _dbContext.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private async Task SeedAsync(Func<IssueBuilder, Issue> state, int issueNumber, MonitoredRepositoryId? repositoryId = null)
    {
        _dbContext.Set<Issue>().Add(
            state(new IssueBuilder().WithMonitoredRepositoryId(repositoryId ?? RepositoryId).WithIssueNumber(issueNumber)));
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();
    }

    [Fact]
    public async Task ReturnsTheIssuesInReviewAndInEveryStateOfAConflictFix()
    {
        // Arrange
        await SeedAsync(b => b.Review(), 1);
        await SeedAsync(b => b.RevisionQueued(), 2);
        await SeedAsync(b => b.RevisionInProgress(), 3);
        await SeedAsync(b => b.RebasePendingFromRevision(), 4);
        await SeedAsync(b => b.ChecksPendingFromRevision(), 5);
        await SeedAsync(b => b.ReviewQueued(), 6);
        await SeedAsync(b => b.ReviewInProgress(), 7);

        // Act
        IReadOnlySet<int> numbers = await _sut.GetReviewCycleIssueNumbersAsync(
            RepositoryId,
            TestContext.Current.CancellationToken);

        // Assert
        numbers.Order().ShouldBe([1, 2, 3, 4, 5, 6, 7]);
    }

    [Fact]
    public async Task LeavesOutIssuesThatLeftTheCycleAndIssuesOfOtherRepositories()
    {
        // Arrange
        await SeedAsync(b => b.Review(), 1);
        await SeedAsync(b => b.MergePending(), 2);
        await SeedAsync(b => b.Merged(), 3);
        await SeedAsync(b => b.ContinuableFailedFromReview(), 4);
        await SeedAsync(b => b.AwaitingInput(), 5);
        await SeedAsync(b => b.ReviewFailed(), 6);
        await SeedAsync(b => b.Review(), 7, MonitoredRepositoryId.New());

        // Act
        IReadOnlySet<int> numbers = await _sut.GetReviewCycleIssueNumbersAsync(
            RepositoryId,
            TestContext.Current.CancellationToken);

        // Assert
        numbers.ShouldBe(new HashSet<int> { 1 });
    }
}
