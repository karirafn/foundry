using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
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

/// <summary>
/// The board summary's conflict wait: the slot holder a conflicting review issue's fix waits for, on the list, the
/// board and the single summary the SignalR broadcast sends.
/// </summary>
public sealed class GetIssueSummaryAsync_ConflictWait : IAsyncDisposable
{
    private const int WaitingNumber = 42;
    private const int OtherNumber = 43;
    private const int HolderNumber = 7;

    private static readonly MonitoredRepositoryId RepositoryId = MonitoredRepositoryId.New();

    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;
    private readonly RecordingReviewConflictQueries _reviewConflict = new();
    private readonly IIssueQueries _sut;

    public GetIssueSummaryAsync_ConflictWait()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        DbContextOptions<FoundryDbContext> options = new DbContextOptionsBuilder<FoundryDbContext>()
            .UseSqlite(_connection)
            .Options;

        _dbContext = new FoundryDbContext(options);
        _dbContext.Database.EnsureCreated();
        StubRepositorySlugQueries slugQueries = new();
        slugQueries.AddSlug(RepositoryId, "owner/repo");
        _sut = new IssueQueries(
            _dbContext,
            slugQueries,
            new NullRepositoryEligibilityQuery(),
            new NullWorkerRunQueries(),
            new InFlightWorkerCountQuery(_dbContext, new NullWorkerRunQueries()),
            new NullGlobalSettingsQueries(),
            new NullMergeQueueQueries(),
            _reviewConflict,
            new NullRepositoryLifecycleSettingsQueries(),
            new StubPostmortemStatusQueries(),
            new StubPendingPostmortemQueries(),
            new StubRevertedFileRestoreQueries(),
            new NullChecksRunQueries(),
            new NullChecksRunQueries(),
            TimeProvider.System);
        _reviewConflict.Waits[WaitingNumber] = HolderNumber;
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _dbContext.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private static IssueBuilder Builder(int issueNumber) =>
        new IssueBuilder().WithMonitoredRepositoryId(RepositoryId).WithIssueNumber(issueNumber);

    private async Task<IssueId> SeedAsync(Issue issue)
    {
        _dbContext.Set<Issue>().Add(issue);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();
        return issue.Id;
    }

    [Fact]
    public async Task TheSingleSummaryOfAWaitingReviewIssue_CarriesTheHolderReadForItsVerifiedHead()
    {
        // Arrange
        IssueId id = await SeedAsync(Builder(WaitingNumber).WithVerifiedHeadSha("abc123").Review());

        // Act
        IssueSummary? summary = await _sut.GetIssueSummaryAsync(id, TestContext.Current.CancellationToken);

        // Assert
        summary.ShouldNotBeNull().ConflictWaitsFor.ShouldBe(HolderNumber);
        _reviewConflict.BatchReads.ShouldHaveSingleItem().ShouldBe([(RepositoryId, WaitingNumber, "abc123")]);
    }

    [Fact]
    public async Task TheSingleSummaryOfAnIssueNotInReview_ReadsNoConflictWait()
    {
        // Arrange
        IssueId id = await SeedAsync(Builder(WaitingNumber).RebasePending());

        // Act
        IssueSummary? summary = await _sut.GetIssueSummaryAsync(id, TestContext.Current.CancellationToken);

        // Assert
        summary.ShouldNotBeNull().ConflictWaitsFor.ShouldBeNull();
        _reviewConflict.BatchReads.ShouldBeEmpty();
    }

    [Fact]
    public async Task TheListSummaries_CarryTheHolderOnlyForTheWaitingReviewIssue()
    {
        // Arrange
        await SeedAsync(Builder(WaitingNumber).WithVerifiedHeadSha("abc123").Review());
        await SeedAsync(Builder(OtherNumber).WithVerifiedHeadSha("def456").Review());

        // Act
        IReadOnlyList<IssueSummary> summaries = await _sut.GetIssueSummariesAsync(
            repositoryId: null,
            TestContext.Current.CancellationToken);

        // Assert
        summaries.Select(s => (s.IssueNumber, s.ConflictWaitsFor))
            .ShouldBe([(WaitingNumber, HolderNumber), (OtherNumber, null)], ignoreOrder: true);
        _reviewConflict.BatchReads.ShouldHaveSingleItem().Count.ShouldBe(2);
    }

    [Fact]
    public async Task TheBoardSummaries_CarryTheHolderOnlyForTheWaitingReviewIssue()
    {
        // Arrange
        await SeedAsync(Builder(WaitingNumber).WithVerifiedHeadSha("abc123").Review());
        await SeedAsync(Builder(OtherNumber).Detected());

        // Act
        IReadOnlyList<IssueSummary> summaries = await _sut.GetActiveIssueSummariesAsync(
            repositoryId: null,
            states: null,
            TestContext.Current.CancellationToken);

        // Assert
        summaries.Select(s => (s.IssueNumber, s.ConflictWaitsFor))
            .ShouldBe([(WaitingNumber, HolderNumber), (OtherNumber, null)], ignoreOrder: true);
        _reviewConflict.BatchReads.ShouldHaveSingleItem().ShouldBe([(RepositoryId, WaitingNumber, "abc123")]);
    }
}
