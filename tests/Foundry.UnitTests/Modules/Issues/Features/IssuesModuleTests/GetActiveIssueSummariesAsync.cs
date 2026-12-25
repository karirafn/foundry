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

public sealed class GetActiveIssueSummariesAsync : IAsyncDisposable
{
    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;
    private readonly StubMergeQueueQueries _mergeQueue = new();
    private readonly IIssueQueries _sut;

    private static readonly DateTimeOffset Now = new(2026, 6, 26, 12, 0, 0, TimeSpan.Zero);

    public GetActiveIssueSummariesAsync()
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
            _mergeQueue,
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

    private DetectedIssue SeedDetectedIssue(MonitoredRepositoryId repositoryId, int issueNumber, DateTimeOffset? detectedAt = null)
    {
        DetectedIssue detected = new IssueBuilder()
            .WithMonitoredRepositoryId(repositoryId)
            .WithIssueNumber(issueNumber)
            .WithTitle($"Issue {issueNumber}")
            .WithDetectedAt(detectedAt ?? Now)
            .Detected();
        _dbContext.Set<Issue>().Add(detected);
        _dbContext.SaveChanges();
        return detected;
    }

    private FreshQueuedIssue SeedQueuedIssue(MonitoredRepositoryId repositoryId, int issueNumber)
    {
        FreshQueuedIssue queued = new IssueBuilder()
            .WithMonitoredRepositoryId(repositoryId)
            .WithIssueNumber(issueNumber)
            .WithTitle($"Issue {issueNumber}")
            .WithDetectedAt(Now)
            .FreshQueued();
        _dbContext.Set<Issue>().Add(queued);
        _dbContext.SaveChanges();
        return queued;
    }

    private CompletedIssue SeedCompletedIssue(MonitoredRepositoryId repositoryId, int issueNumber)
    {
        CompletedIssue completed = new IssueBuilder()
            .WithMonitoredRepositoryId(repositoryId)
            .WithIssueNumber(issueNumber)
            .WithTitle($"Issue {issueNumber}")
            .WithDetectedAt(Now)
            .WithBranchName("feat/1-fix")
            .WithPullRequestUrl("https://github.com/owner/repo/pull/10")
            .WithFeedbackCutoffAt(Now)
            .WithCompletedAt(Now)
            .Completed();
        _dbContext.Set<Issue>().Add(completed);
        _dbContext.SaveChanges();
        return completed;
    }

    private UnchangedIssue SeedUnchangedIssue(MonitoredRepositoryId repositoryId, int issueNumber)
    {
        UnchangedIssue unchanged = new IssueBuilder()
            .WithMonitoredRepositoryId(repositoryId)
            .WithIssueNumber(issueNumber)
            .WithTitle($"Issue {issueNumber}")
            .WithDetectedAt(Now)
            .Unchanged();
        _dbContext.Set<Issue>().Add(unchanged);
        _dbContext.SaveChanges();
        return unchanged;
    }

    [Fact]
    public async Task WhenNullStates_ReturnsAllActiveIssues()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        SeedDetectedIssue(repositoryId, issueNumber: 1);
        SeedQueuedIssue(repositoryId, issueNumber: 2);
        SeedCompletedIssue(repositoryId, issueNumber: 3);

        // Act
        IReadOnlyList<IssueSummary> result = await _sut.GetActiveIssueSummariesAsync(
            repositoryId: null,
            states: null,
            TestContext.Current.CancellationToken);

        // Assert
        result.Count.ShouldBe(2);
        result.ShouldContain(s => s.State == "detected");
        result.ShouldContain(s => s.State == "queued");
        result.ShouldNotContain(s => s.State == "completed");
    }

    [Fact]
    public async Task WhenEmptyStates_ReturnsAllActiveIssues()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        SeedDetectedIssue(repositoryId, issueNumber: 1);
        SeedCompletedIssue(repositoryId, issueNumber: 2);

        // Act
        IReadOnlyList<IssueSummary> result = await _sut.GetActiveIssueSummariesAsync(
            repositoryId: null,
            states: [],
            TestContext.Current.CancellationToken);

        // Assert
        result.ShouldHaveSingleItem();
        result[0].State.ShouldBe("detected");
    }

    [Fact]
    public async Task WhenExplicitStateSubset_ReturnsOnlyThoseStates()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        SeedDetectedIssue(repositoryId, issueNumber: 1);
        SeedQueuedIssue(repositoryId, issueNumber: 2);
        SeedCompletedIssue(repositoryId, issueNumber: 3);

        // Act
        IReadOnlyList<IssueSummary> result = await _sut.GetActiveIssueSummariesAsync(
            repositoryId: null,
            states: ["detected"],
            TestContext.Current.CancellationToken);

        // Assert
        result.ShouldHaveSingleItem();
        result[0].State.ShouldBe("detected");
    }

    [Fact]
    public async Task WhenFilteredByRepositoryId_ReturnsOnlyMatchingRepoIssues()
    {
        // Arrange
        MonitoredRepositoryId targetRepo = MonitoredRepositoryId.New();
        MonitoredRepositoryId otherRepo = MonitoredRepositoryId.New();
        SeedDetectedIssue(targetRepo, issueNumber: 1);
        SeedDetectedIssue(otherRepo, issueNumber: 2);

        // Act
        IReadOnlyList<IssueSummary> result = await _sut.GetActiveIssueSummariesAsync(
            repositoryId: targetRepo,
            states: null,
            TestContext.Current.CancellationToken);

        // Assert
        result.ShouldHaveSingleItem();
        result[0].IssueNumber.ShouldBe(1);
    }

    [Fact]
    public async Task WhenMultipleNonQueuedActiveIssues_OrderedByDetectedAtDescending()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        DateTimeOffset earlier = Now.AddHours(-2);
        DateTimeOffset later = Now.AddHours(-1);
        SeedDetectedIssue(repositoryId, issueNumber: 1, detectedAt: earlier);
        SeedDetectedIssue(repositoryId, issueNumber: 2, detectedAt: later);

        // Act
        IReadOnlyList<IssueSummary> result = await _sut.GetActiveIssueSummariesAsync(
            repositoryId: null,
            states: null,
            TestContext.Current.CancellationToken);

        // Assert
        result.Count.ShouldBe(2);
        result[0].IssueNumber.ShouldBe(2);
        result[1].IssueNumber.ShouldBe(1);
    }

    [Fact]
    public async Task WhenCompletedIssueExists_ExcludesItFromNullStatesResult()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        SeedDetectedIssue(repositoryId, issueNumber: 1);
        SeedCompletedIssue(repositoryId, issueNumber: 2);
        SeedUnchangedIssue(repositoryId, issueNumber: 3);

        // Act
        IReadOnlyList<IssueSummary> result = await _sut.GetActiveIssueSummariesAsync(
            repositoryId: null,
            states: null,
            TestContext.Current.CancellationToken);

        // Assert — completed is resolved and excluded; unchanged is active and included
        result.Count.ShouldBe(2);
        result.ShouldContain(s => s.State == "detected");
        result.ShouldContain(s => s.State == "unchanged");
        result.ShouldNotContain(s => s.State == "completed");
    }

    private MergePendingIssue SeedMergePendingIssue(MonitoredRepositoryId repositoryId, int issueNumber)
    {
        MergePendingIssue issue = new IssueBuilder()
            .WithMonitoredRepositoryId(repositoryId)
            .WithIssueNumber(issueNumber)
            .WithDetectedAt(Now)
            .MergePending();
        _dbContext.Set<Issue>().Add(issue);
        _dbContext.SaveChanges();
        return issue;
    }

    [Fact]
    public async Task WhenAMergePendingIssueWaitsToCatchUp_ItsMergeStepIsWaiting()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        SeedMergePendingIssue(repositoryId, 41);
        SeedMergePendingIssue(repositoryId, 42);
        _mergeQueue.Waiting.Add((repositoryId, 42));

        // Act
        IReadOnlyList<IssueSummary> result = await _sut.GetActiveIssueSummariesAsync(
            repositoryId: null,
            states: null,
            TestContext.Current.CancellationToken);

        // Assert
        result.OrderBy(s => s.IssueNumber)
            .Select(s => (s.IssueNumber, s.Lifecycle.ShouldNotBeNull().Single(l => l.Status == LifecycleStepInfo.CurrentStatus).Phase))
            .ShouldBe([(41, "running"), (42, "waiting")]);
    }

    [Fact]
    public async Task WhenIssuesAreMergePending_ReadsWaitingEntriesOnceForTheirRepositories()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        MonitoredRepositoryId otherRepositoryId = MonitoredRepositoryId.New();
        SeedMergePendingIssue(repositoryId, 41);
        SeedMergePendingIssue(otherRepositoryId, 42);
        SeedQueuedIssue(MonitoredRepositoryId.New(), 43);

        // Act
        await _sut.GetActiveIssueSummariesAsync(repositoryId: null, states: null, TestContext.Current.CancellationToken);

        // Assert
        _mergeQueue.WaitingReads.ShouldHaveSingleItem().ShouldBe([repositoryId, otherRepositoryId], ignoreOrder: true);
    }

    [Fact]
    public async Task WhenNoIssueIsMergePending_ReadsNoWaitingEntries()
    {
        // Arrange
        SeedQueuedIssue(MonitoredRepositoryId.New(), 41);

        // Act
        await _sut.GetActiveIssueSummariesAsync(repositoryId: null, states: null, TestContext.Current.CancellationToken);

        // Assert
        _mergeQueue.WaitingReads.ShouldBeEmpty();
    }
}
