using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Issues.Features;
using Foundry.Modules.Issues.Features.Claiming;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;
using Foundry.Shared.Infrastructure;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Features.IssuesModuleTests;

public sealed class GetReviewIssuesAsync : IAsyncDisposable
{
    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;
    private readonly IIssueQueries _sut;

    public GetReviewIssuesAsync()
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

    private async Task<ReviewIssue> CreateAndPersistReviewIssueAsync(
        MonitoredRepositoryId repositoryId,
        int issueNumber,
        string pullRequestUrl,
        ChecksOutcome? checksOutcome = null)
    {
        DetectedIssue detected = new IssueBuilder()
            .WithMonitoredRepositoryId(repositoryId)
            .WithIssueNumber(issueNumber)
            .WithTitle($"Issue {issueNumber}")
            .Detected();

        _dbContext.Set<Issue>().Add(detected);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        FreshQueuedIssue queued = detected.Enqueue();
        await _dbContext.TransitionAsync(detected, queued, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);

        InProgressIssue inProgress = queued.Claim(WorkerRunId.New(), DateTimeOffset.UtcNow);
        await _dbContext.TransitionAsync(queued, inProgress, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);

        RebasePendingIssue rebasePending = inProgress.MarkRebasePending($"feat/issue-{issueNumber}", pullRequestUrl, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        await _dbContext.TransitionAsync(inProgress, rebasePending, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);

        ChecksPendingIssue checksPending = rebasePending.MarkChecksPending(new RebaseOutcome.UpToDate(), DateTimeOffset.UtcNow);
        await _dbContext.TransitionAsync(rebasePending, checksPending, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);

        MarkReadyPendingIssue markReadyPending = (MarkReadyPendingIssue)checksPending.ToReview(
            checksOutcome ?? new ChecksOutcome.Passed(),
            "0a1b2c3d",
            DateTimeOffset.UtcNow);
        await _dbContext.TransitionAsync(checksPending, markReadyPending, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);

        // The mark-ready step failed open, so the pull request reaches review unmarked (ADR 0120).
        ReviewIssue review = markReadyPending.ResolveMarkReady(marked: false, DateTimeOffset.UtcNow);
        await _dbContext.TransitionAsync(markReadyPending, review, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);

        return review;
    }

    [Fact]
    public async Task WhenNoReviewIssuesExist_ReturnsEmptyList()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();

        // Act
        IReadOnlyList<ReviewIssueInfo> result = await _sut.GetReviewIssuesAsync(
            repositoryId,
            TestContext.Current.CancellationToken);

        // Assert
        result.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenReviewIssuesExistForRepository_ReturnsIssueNumberAndPullRequestUrl()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        const string pullRequestUrl = "https://github.com/owner/repo/pull/42";

        await CreateAndPersistReviewIssueAsync(repositoryId, issueNumber: 10, pullRequestUrl);

        // Act
        IReadOnlyList<ReviewIssueInfo> result = await _sut.GetReviewIssuesAsync(
            repositoryId,
            TestContext.Current.CancellationToken);

        // Assert
        ReviewIssueInfo info = result.ShouldHaveSingleItem();
        info.ShouldSatisfyAllConditions(
            () => info.IssueNumber.ShouldBe(10),
            () => info.PullRequestUrl.ShouldBe(pullRequestUrl));
    }

    [Fact]
    public async Task WhenReviewIssueExists_ReturnsFeedbackCutoffAt()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        const string pullRequestUrl = "https://github.com/owner/repo/pull/42";

        ReviewIssue review = await CreateAndPersistReviewIssueAsync(repositoryId, issueNumber: 10, pullRequestUrl);

        // Act
        IReadOnlyList<ReviewIssueInfo> result = await _sut.GetReviewIssuesAsync(
            repositoryId,
            TestContext.Current.CancellationToken);

        // Assert
        ReviewIssueInfo info = result.ShouldHaveSingleItem();
        info.FeedbackCutoffAt.ShouldBe(review.FeedbackCutoffAt);
    }

    [Fact]
    public async Task WhenReviewIssuesExistForDifferentRepository_ReturnsOnlyMatchingRepository()
    {
        // Arrange
        MonitoredRepositoryId targetRepo = MonitoredRepositoryId.New();
        MonitoredRepositoryId otherRepo = MonitoredRepositoryId.New();

        await CreateAndPersistReviewIssueAsync(targetRepo, issueNumber: 10, "https://github.com/owner/repo/pull/10");
        await CreateAndPersistReviewIssueAsync(otherRepo, issueNumber: 20, "https://github.com/owner/repo/pull/20");

        // Act
        IReadOnlyList<ReviewIssueInfo> result = await _sut.GetReviewIssuesAsync(
            targetRepo,
            TestContext.Current.CancellationToken);

        // Assert
        ReviewIssueInfo info = result.ShouldHaveSingleItem();
        info.IssueNumber.ShouldBe(10);
    }

    [Fact]
    public async Task WhenNonReviewIssuesExist_DoesNotIncludeNonReviewIssues()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();

        DetectedIssue detected = new IssueBuilder()
            .WithMonitoredRepositoryId(repositoryId)
            .WithIssueNumber(5)
            .WithTitle("Detected Issue")
            .Detected();

        _dbContext.Set<Issue>().Add(detected);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        // Act
        IReadOnlyList<ReviewIssueInfo> result = await _sut.GetReviewIssuesAsync(
            repositoryId,
            TestContext.Current.CancellationToken);

        // Assert
        result.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenReviewIssueChecksPassed_ReportsChecksPassed()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        await CreateAndPersistReviewIssueAsync(repositoryId, issueNumber: 10, "https://github.com/owner/repo/pull/42", new ChecksOutcome.Passed());

        // Act
        IReadOnlyList<ReviewIssueInfo> result = await _sut.GetReviewIssuesAsync(
            repositoryId,
            TestContext.Current.CancellationToken);

        // Assert
        result.ShouldHaveSingleItem().ChecksPassed.ShouldBeTrue();
    }

    [Fact]
    public async Task WhenReviewIssueChecksStillFailing_ReportsChecksNotPassed()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        await CreateAndPersistReviewIssueAsync(
            repositoryId,
            issueNumber: 10,
            "https://github.com/owner/repo/pull/42",
            new ChecksOutcome.StillFailing([new FailingCheck("build", "failed", null)]));

        // Act
        IReadOnlyList<ReviewIssueInfo> result = await _sut.GetReviewIssuesAsync(
            repositoryId,
            TestContext.Current.CancellationToken);

        // Assert
        result.ShouldHaveSingleItem().ChecksPassed.ShouldBeFalse();
    }

    // An InfrastructureFailed verdict is not Passed, so the review pass re-reads its checks on an unchanged head and
    // a green retry returns it to the checks gate (issue #969, ADR 0108).
    [Fact]
    public async Task WhenReviewIssueChecksInfrastructureFailed_ReportsChecksNotPassed()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        await CreateAndPersistReviewIssueAsync(
            repositoryId,
            issueNumber: 10,
            "https://gitlab.com/group/project/-/merge_requests/42",
            new ChecksOutcome.InfrastructureFailed(
                [new FailingCheck("build", "ci_quota_exceeded", null, IsInfrastructureFailure: true)]));

        // Act
        IReadOnlyList<ReviewIssueInfo> result = await _sut.GetReviewIssuesAsync(
            repositoryId,
            TestContext.Current.CancellationToken);

        // Assert
        result.ShouldHaveSingleItem().ChecksPassed.ShouldBeFalse();
    }

    [Fact]
    public async Task WhenReviewIssuePullRequestMarkedReady_ReportsMarkedReady()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        const string pullRequestUrl = "https://github.com/owner/repo/pull/42";
        ReviewIssue review = await CreateAndPersistReviewIssueAsync(repositoryId, issueNumber: 10, pullRequestUrl);
        review.RecordPullRequestMarkedReady(pullRequestUrl);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        IReadOnlyList<ReviewIssueInfo> result = await _sut.GetReviewIssuesAsync(
            repositoryId,
            TestContext.Current.CancellationToken);

        // Assert
        result.ShouldHaveSingleItem().IsPullRequestMarkedReady.ShouldBeTrue();
    }

    [Fact]
    public async Task WhenReviewIssuePullRequestNeverMarkedReady_ReportsNotMarkedReady()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        await CreateAndPersistReviewIssueAsync(repositoryId, issueNumber: 10, "https://github.com/owner/repo/pull/42");

        // Act
        IReadOnlyList<ReviewIssueInfo> result = await _sut.GetReviewIssuesAsync(
            repositoryId,
            TestContext.Current.CancellationToken);

        // Assert
        result.ShouldHaveSingleItem().IsPullRequestMarkedReady.ShouldBeFalse();
    }
}
