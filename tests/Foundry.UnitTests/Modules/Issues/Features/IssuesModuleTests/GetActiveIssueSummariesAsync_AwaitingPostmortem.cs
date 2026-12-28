using Foundry.Modules.Improvement.Contracts.Queries;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Features;
using Foundry.Modules.Issues.Features.Claiming;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Testing;
using Foundry.UnitTests.Modules.Monitoring.Features.Providers.Feedback;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Features.IssuesModuleTests;

/// <summary>
/// The unfiltered board list keeps a completed issue while its post-mortem is pending, so the board can keep its row
/// until the post-mortem ends; a list filtered by state is unchanged.
/// </summary>
public sealed class GetActiveIssueSummariesAsync_AwaitingPostmortem : IAsyncDisposable
{
    private static readonly DateTimeOffset FinishedAt = new(2026, 12, 11, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Now = FinishedAt.AddHours(18);

    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;
    private readonly StubPostmortemStatusQueries _postmortems = new();
    private readonly MonitoredRepositoryId _repositoryId = MonitoredRepositoryId.New();

    public GetActiveIssueSummariesAsync_AwaitingPostmortem()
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

    private IIssueQueries CreateSut(DateTimeOffset now) =>
        new IssueQueries(
            _dbContext,
            new NullRepositorySlugQueries(),
            new NullRepositoryEligibilityQuery(),
            new NullWorkerRunQueries(),
            new InFlightWorkerCountQuery(_dbContext, new NullWorkerRunQueries()),
            new NullGlobalSettingsQueries(),
            new NullMergeQueueQueries(),
            new NullReviewConflictQueries(),
            new NullRepositoryLifecycleSettingsQueries(),
            _postmortems,
            new StubPendingPostmortemQueries(),
            new StubRevertedFileRestoreQueries(),
            new NullChecksRunQueries(),
            new NullChecksRunQueries(),
            new FakeTimeProvider(now));

    private CompletedIssue SeedCompleted(
        int issueNumber,
        string? recordStatus,
        MonitoredRepositoryId? repositoryId = null,
        DateTimeOffset? detectedAt = null)
    {
        CompletedIssue completed = new IssueBuilder()
            .WithMonitoredRepositoryId(repositoryId ?? _repositoryId)
            .WithIssueNumber(issueNumber)
            .WithDetectedAt(detectedAt ?? FinishedAt.AddDays(-1))
            .WithCompletedAt(FinishedAt)
            .Completed();
        _dbContext.Set<Issue>().Add(completed);
        _dbContext.SaveChanges();

        if (recordStatus is not null)
        {
            _postmortems.Records[completed.Id.Value] =
                new PostmortemStatusInfo(recordStatus, SkippedReason: null, FailureCategory: null, FinishedAt);
        }

        return completed;
    }

    private DetectedIssue SeedDetected(int issueNumber, DateTimeOffset detectedAt)
    {
        DetectedIssue detected = new IssueBuilder()
            .WithMonitoredRepositoryId(_repositoryId)
            .WithIssueNumber(issueNumber)
            .WithDetectedAt(detectedAt)
            .Detected();
        _dbContext.Set<Issue>().Add(detected);
        _dbContext.SaveChanges();
        return detected;
    }

    private Task<IReadOnlyList<IssueSummary>> ListAsync(
        DateTimeOffset now,
        MonitoredRepositoryId? repositoryId = null,
        IReadOnlyCollection<string>? states = null) =>
        CreateSut(now).GetActiveIssueSummariesAsync(repositoryId, states, TestContext.Current.CancellationToken);

    [Theory]
    [InlineData(PostmortemStatusTokens.Requested)]
    [InlineData(PostmortemStatusTokens.Claimed)]
    [InlineData(PostmortemStatusTokens.Running)]
    public async Task WhenTheCompletedIssuesPostmortemIsPending_ListsItAsAwaitingPostmortem(string status)
    {
        // Arrange
        CompletedIssue completed = SeedCompleted(issueNumber: 1, status);

        // Act
        IReadOnlyList<IssueSummary> result = await ListAsync(Now);

        // Assert
        IssueSummary summary = result.ShouldHaveSingleItem();
        (summary.Id, summary.State, summary.AwaitsPostmortem).ShouldBe((completed.Id.Value, "completed", true));
    }

    [Theory]
    [InlineData(PostmortemStatusTokens.Skipped)]
    [InlineData(PostmortemStatusTokens.Completed)]
    [InlineData(PostmortemStatusTokens.Failed)]
    public async Task WhenTheCompletedIssuesPostmortemHasEnded_LeavesItOff(string status)
    {
        // Arrange
        SeedCompleted(issueNumber: 1, status);

        // Act
        IReadOnlyList<IssueSummary> result = await ListAsync(FinishedAt);

        // Assert
        result.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenTheCompletedIssueHasNoRecordInsideTheDecisionWindow_ListsIt()
    {
        // Arrange
        CompletedIssue completed = SeedCompleted(issueNumber: 1, recordStatus: null);

        // Act
        IReadOnlyList<IssueSummary> result = await ListAsync(FinishedAt.AddSeconds(30));

        // Assert
        result.ShouldHaveSingleItem().Id.ShouldBe(completed.Id.Value);
    }

    [Fact]
    public async Task WhenTheCompletedIssueHasNoRecordAfterTheDecisionWindow_LeavesItOff()
    {
        // Arrange
        SeedCompleted(issueNumber: 1, recordStatus: null);

        // Act
        IReadOnlyList<IssueSummary> result = await ListAsync(FinishedAt.AddMinutes(1));

        // Assert
        result.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenFilteredByRepository_LeavesOffAwaitingIssuesOfOtherRepositories()
    {
        // Arrange
        CompletedIssue mine = SeedCompleted(issueNumber: 1, PostmortemStatusTokens.Requested);
        SeedCompleted(issueNumber: 2, PostmortemStatusTokens.Requested, repositoryId: MonitoredRepositoryId.New());

        // Act
        IReadOnlyList<IssueSummary> result = await ListAsync(Now, _repositoryId);

        // Assert
        result.ShouldHaveSingleItem().Id.ShouldBe(mine.Id.Value);
    }

    [Fact]
    public async Task WhenStatesAreGiven_LeavesOffAwaitingCompletedIssues()
    {
        // Arrange
        DetectedIssue detected = SeedDetected(issueNumber: 1, FinishedAt);
        SeedCompleted(issueNumber: 2, PostmortemStatusTokens.Requested);

        // Act
        IReadOnlyList<IssueSummary> result = await ListAsync(Now, states: ["detected"]);

        // Assert
        result.ShouldHaveSingleItem().Id.ShouldBe(detected.Id.Value);
    }

    [Fact]
    public async Task WhenAwaitingIssuesAreListed_TheySortAmongTheActiveIssuesByDetectionNewestFirst()
    {
        // Arrange
        DetectedIssue newest = SeedDetected(issueNumber: 1, FinishedAt.AddDays(-1));
        CompletedIssue middle = SeedCompleted(
            issueNumber: 2,
            PostmortemStatusTokens.Requested,
            detectedAt: FinishedAt.AddDays(-2));
        DetectedIssue oldest = SeedDetected(issueNumber: 3, FinishedAt.AddDays(-3));

        // Act
        IReadOnlyList<IssueSummary> result = await ListAsync(Now);

        // Assert
        result.Select(s => s.Id).ShouldBe([newest.Id.Value, middle.Id.Value, oldest.Id.Value]);
    }
}
