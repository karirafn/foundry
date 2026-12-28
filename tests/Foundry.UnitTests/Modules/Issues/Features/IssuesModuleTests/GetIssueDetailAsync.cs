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

public sealed class GetIssueDetailAsync : IAsyncDisposable
{
    private const string RepositorySlug = "owner/repo";

    private static readonly MonitoredRepositoryId RepositoryId = MonitoredRepositoryId.New();

    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;
    private readonly IIssueQueries _sut;
    private readonly StubRepositorySlugQueries _slugQueries;

    public GetIssueDetailAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        DbContextOptions<FoundryDbContext> options = new DbContextOptionsBuilder<FoundryDbContext>()
            .UseSqlite(_connection)
            .Options;

        _dbContext = new FoundryDbContext(options);
        _dbContext.Database.EnsureCreated();
        _slugQueries = new StubRepositorySlugQueries();
        _slugQueries.AddSlug(RepositoryId, RepositorySlug);
        _sut = new IssueQueries(
            _dbContext,
            _slugQueries,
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

    private async Task<DetectedIssue> SaveDetectedIssueAsync(
        int issueNumber = 1,
        string title = "Issue title",
        IReadOnlyList<string>? labels = null)
    {
        DetectedIssue issue = new IssueBuilder()
            .WithMonitoredRepositoryId(RepositoryId)
            .WithIssueNumber(issueNumber)
            .WithTitle(title)
            .WithLabels(labels ?? [])
            .Detected();

        _dbContext.Set<Issue>().Add(issue);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        return issue;
    }

    private async Task<ReviewIssue> ReviewThroughChecksGateAsync(InProgressIssue inProgress, DateTimeOffset feedbackCutoffAt)
    {
        RebasePendingIssue rebasePending = inProgress.MarkRebasePending(
            branchName: "feat/issue-1",
            pullRequestUrl: "https://github.com/owner/repo/pull/42",
            feedbackCutoffAt: feedbackCutoffAt,
            DateTimeOffset.UtcNow);
        await _dbContext.TransitionAsync(inProgress, rebasePending, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);

        ChecksPendingIssue checksPending = rebasePending.MarkChecksPending(new RebaseOutcome.UpToDate(), DateTimeOffset.UtcNow);
        await _dbContext.TransitionAsync(rebasePending, checksPending, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);

        ReviewIssue review = checksPending.ToReviewMarkedReady(new ChecksOutcome.Passed(), "0a1b2c3d", DateTimeOffset.UtcNow);
        await _dbContext.TransitionAsync(checksPending, review, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);
        return review;
    }

    [Fact]
    public async Task WhenIssueDoesNotExist_ReturnsNotFoundError()
    {
        // Arrange
        IssueId nonExistentId = IssueId.New();

        // Act
        Result<IssueDetail> result = await _sut.GetIssueDetailAsync(
            nonExistentId,
            TestContext.Current.CancellationToken);

        // Assert
        result.IsFailure.ShouldBeTrue();
        Result<IssueDetail>.Failure failure = result.ShouldBeOfType<Result<IssueDetail>.Failure>();
        failure.Error.Code.ShouldBe("Issue.NotFound");
    }

    [Fact]
    public async Task WhenDetectedIssueExists_ReturnsCoreFields()
    {
        // Arrange
        DateTimeOffset detectedAt = DateTimeOffset.UtcNow;
        DetectedIssue issue = new IssueBuilder()
            .WithMonitoredRepositoryId(RepositoryId)
            .WithIssueNumber(7)
            .WithTitle("A detected issue")
            .WithLabels(["bug", "foundry"])
            .WithDetectedAt(detectedAt)
            .Detected();

        _dbContext.Set<Issue>().Add(issue);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        Result<IssueDetail> result = await _sut.GetIssueDetailAsync(
            issue.Id,
            TestContext.Current.CancellationToken);

        // Assert
        IssueDetail detail = result.ShouldBeOfType<Result<IssueDetail>.Success>().Value;
        detail.ShouldSatisfyAllConditions(
            () => detail.Id.ShouldBe(issue.Id.Value),
            () => detail.IssueNumber.ShouldBe(7),
            () => detail.Title.ShouldBe("A detected issue"),
            () => detail.State.ShouldBe("detected"),
            () => detail.RepositorySlug.ShouldBe(RepositorySlug),
            () => detail.DetectedAt.ShouldBe(detectedAt, tolerance: TimeSpan.FromSeconds(1)),
            () => detail.Url.ShouldBe("https://github.com/owner/repo/issues/1"),
            () => detail.Author.ShouldBe("octocat"),
            () => detail.Labels.ShouldBe(["bug", "foundry"]),
            () => detail.StateDetails.ShouldBeNull());
    }

    [Fact]
    public async Task WhenBlockedIssueExists_ReturnsStateDetailsWithBlockedBy()
    {
        // Arrange
        DetectedIssue detected = await SaveDetectedIssueAsync(issueNumber: 5);
        BlockedIssue blocked = detected.Block([2, 3]);
        await _dbContext.TransitionAsync(detected, blocked, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        Result<IssueDetail> result = await _sut.GetIssueDetailAsync(
            blocked.Id,
            TestContext.Current.CancellationToken);

        // Assert
        IssueDetail detail = result.ShouldBeOfType<Result<IssueDetail>.Success>().Value;
        detail.State.ShouldBe("blocked");
        IssueStateDetails stateDetails = detail.StateDetails.ShouldNotBeNull();
        stateDetails.BlockedBy.ShouldNotBeNull().Select(b => b.IssueNumber).ShouldBe([2, 3]);
    }

    [Fact]
    public async Task WhenReviewIssueExists_ReturnsStateDetailsWithReviewFields()
    {
        // Arrange
        DetectedIssue detected = await SaveDetectedIssueAsync();
        FreshQueuedIssue queued = detected.Enqueue();
        await _dbContext.TransitionAsync(detected, queued, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);

        WorkerRunId workerRunId = WorkerRunId.New();
        InProgressIssue inProgress = queued.Claim(workerRunId, DateTimeOffset.UtcNow);
        await _dbContext.TransitionAsync(queued, inProgress, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);

        DateTimeOffset feedbackCutoffAt = DateTimeOffset.UtcNow.AddDays(1);
        ReviewIssue review = await ReviewThroughChecksGateAsync(inProgress, feedbackCutoffAt);
        _dbContext.ChangeTracker.Clear();

        // Act
        Result<IssueDetail> result = await _sut.GetIssueDetailAsync(
            review.Id,
            TestContext.Current.CancellationToken);

        // Assert
        IssueDetail detail = result.ShouldBeOfType<Result<IssueDetail>.Success>().Value;
        detail.State.ShouldBe("review");
        IssueStateDetails stateDetails = detail.StateDetails.ShouldNotBeNull();
        stateDetails.ShouldSatisfyAllConditions(
            () => stateDetails.WorkerRunId.ShouldBe(workerRunId.Value),
            () => stateDetails.BranchName.ShouldBe("feat/issue-1"),
            () => stateDetails.FeedbackCutoffAt.ShouldNotBeNull()
                .ShouldBe(feedbackCutoffAt, tolerance: TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public async Task WhenFailedIssueExists_ReturnsStateDetailsWithFailureFields()
    {
        // Arrange
        DetectedIssue detected = await SaveDetectedIssueAsync();
        FreshQueuedIssue queued = detected.Enqueue();
        await _dbContext.TransitionAsync(detected, queued, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);

        WorkerRunId workerRunId = WorkerRunId.New();
        InProgressIssue inProgress = queued.Claim(workerRunId, DateTimeOffset.UtcNow);
        await _dbContext.TransitionAsync(queued, inProgress, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);

        DateTimeOffset failedAt = DateTimeOffset.UtcNow;
        FailedIssue failed = inProgress.MarkFailed("Container exited non-zero", failedAt, FailureCategory.NonZeroExit);
        await _dbContext.TransitionAsync(inProgress, failed, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        Result<IssueDetail> result = await _sut.GetIssueDetailAsync(
            failed.Id,
            TestContext.Current.CancellationToken);

        // Assert
        IssueDetail detail = result.ShouldBeOfType<Result<IssueDetail>.Success>().Value;
        detail.State.ShouldBe("failed");
        IssueStateDetails stateDetails = detail.StateDetails.ShouldNotBeNull();
        stateDetails.ShouldSatisfyAllConditions(
            () => stateDetails.WorkerRunId.ShouldBe(workerRunId.Value),
            () => stateDetails.FailureReason.ShouldBe("Container exited non-zero"),
            () => stateDetails.FailedAt.ShouldNotBeNull()
                .ShouldBe(failedAt, tolerance: TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public async Task WhenCompletedIssueExists_ReturnsStateDetailsWithCompletedFields()
    {
        // Arrange
        DetectedIssue detected = await SaveDetectedIssueAsync();
        FreshQueuedIssue queued = detected.Enqueue();
        await _dbContext.TransitionAsync(detected, queued, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);

        WorkerRunId workerRunId = WorkerRunId.New();
        InProgressIssue inProgress = queued.Claim(workerRunId, DateTimeOffset.UtcNow);
        await _dbContext.TransitionAsync(queued, inProgress, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);

        ReviewIssue review = await ReviewThroughChecksGateAsync(inProgress, DateTimeOffset.UtcNow.AddDays(1));

        DateTimeOffset completedAt = DateTimeOffset.UtcNow;
        CompletedIssue completed = review.ReactToProviderIssueClosed(pullRequestMerged: false, completedAt)!;
        await _dbContext.TransitionAsync(review, completed, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        Result<IssueDetail> result = await _sut.GetIssueDetailAsync(
            completed.Id,
            TestContext.Current.CancellationToken);

        // Assert
        IssueDetail detail = result.ShouldBeOfType<Result<IssueDetail>.Success>().Value;
        detail.State.ShouldBe("completed");
        IssueStateDetails stateDetails = detail.StateDetails.ShouldNotBeNull();
        stateDetails.ShouldSatisfyAllConditions(
            () => stateDetails.BranchName.ShouldBe("feat/issue-1"),
            () => stateDetails.CompletedAt.ShouldNotBeNull()
                .ShouldBe(completedAt, tolerance: TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public async Task WhenContinuableFailedIssueExists_ReturnsStateDetailsWithContinuableFailedFields()
    {
        // Arrange
        DetectedIssue detected = await SaveDetectedIssueAsync();
        FreshQueuedIssue queued = detected.Enqueue();
        await _dbContext.TransitionAsync(detected, queued, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);

        WorkerRunId workerRunId = WorkerRunId.New();
        InProgressIssue inProgress = queued.Claim(workerRunId, DateTimeOffset.UtcNow);
        await _dbContext.TransitionAsync(queued, inProgress, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);

        DateTimeOffset failedAt = DateTimeOffset.UtcNow;
        ContinuableFailedIssue continuableFailed = inProgress.MarkContinuableFailed(
            branchName: "feat/issue-1",
            failureReason: "Container timeout",
            failureCategory: FailureCategory.NonZeroExit,
            failedAt: failedAt);
        await _dbContext.TransitionAsync(inProgress, continuableFailed, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        Result<IssueDetail> result = await _sut.GetIssueDetailAsync(
            continuableFailed.Id,
            TestContext.Current.CancellationToken);

        // Assert
        IssueDetail detail = result.ShouldBeOfType<Result<IssueDetail>.Success>().Value;
        detail.State.ShouldBe("continuable_failed");
        IssueStateDetails stateDetails = detail.StateDetails.ShouldNotBeNull();
        stateDetails.ShouldSatisfyAllConditions(
            () => stateDetails.WorkerRunId.ShouldBe(workerRunId.Value),
            () => stateDetails.BranchName.ShouldBe("feat/issue-1"),
            () => stateDetails.FailureReason.ShouldBe("Container timeout"),
            () => stateDetails.FailedAt.ShouldNotBeNull()
                .ShouldBe(failedAt, tolerance: TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public async Task WhenContinuationQueuedIssueExists_ReturnsStateDetailsWithBranchName()
    {
        // Arrange
        DetectedIssue detected = await SaveDetectedIssueAsync();
        FreshQueuedIssue queued = detected.Enqueue();
        await _dbContext.TransitionAsync(detected, queued, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);

        WorkerRunId workerRunId = WorkerRunId.New();
        InProgressIssue inProgress = queued.Claim(workerRunId, DateTimeOffset.UtcNow);
        await _dbContext.TransitionAsync(queued, inProgress, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);

        ContinuableFailedIssue continuableFailed = inProgress.MarkContinuableFailed(
            branchName: "feat/issue-1",
            failureReason: "Container timeout",
            failureCategory: FailureCategory.NonZeroExit,
            failedAt: DateTimeOffset.UtcNow);
        await _dbContext.TransitionAsync(inProgress, continuableFailed, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);

        ContinuationQueuedIssue continuationQueued = continuableFailed.Retry(DateTimeOffset.UtcNow);
        await _dbContext.TransitionAsync(continuableFailed, continuationQueued, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        Result<IssueDetail> result = await _sut.GetIssueDetailAsync(
            continuationQueued.Id,
            TestContext.Current.CancellationToken);

        // Assert
        IssueDetail detail = result.ShouldBeOfType<Result<IssueDetail>.Success>().Value;
        detail.State.ShouldBe("continuation_queued");
        IssueStateDetails stateDetails = detail.StateDetails.ShouldNotBeNull();
        stateDetails.BranchName.ShouldBe("feat/issue-1");
    }

    [Fact]
    public async Task WhenTransientFailedIssueHasAttemptsRemaining_ReturnsTransientRetryBlock()
    {
        // Arrange
        DetectedIssue detected = await SaveDetectedIssueAsync();
        FreshQueuedIssue queued = detected.Enqueue();
        await _dbContext.TransitionAsync(detected, queued, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);

        WorkerRunId workerRunId = WorkerRunId.New();
        InProgressIssue inProgress = queued.Claim(workerRunId, DateTimeOffset.UtcNow);
        await _dbContext.TransitionAsync(queued, inProgress, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);

        DateTimeOffset failedAt = DateTimeOffset.UtcNow;
        FailedIssue failed = inProgress.MarkFailed(
            "Transient API error",
            failedAt,
            FailureCategory.TransientApiError);
        await _dbContext.TransitionAsync(inProgress, failed, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // 1 consecutive transient run = attempt number 1 out of max 2, attempts remaining
        NullWorkerRunQueries stubRunQueries = new(consecutiveTransientRuns: 1);
        IIssueQueries sut = new IssueQueries(
            _dbContext,
            _slugQueries,
            new NullRepositoryEligibilityQuery(),
            stubRunQueries,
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

        // Act
        Result<IssueDetail> result = await sut.GetIssueDetailAsync(
            failed.Id,
            TestContext.Current.CancellationToken);

        // Assert
        IssueDetail detail = result.ShouldBeOfType<Result<IssueDetail>.Success>().Value;
        IssueStateDetails stateDetails = detail.StateDetails.ShouldNotBeNull();
        TransientRetryDetails retryDetails = stateDetails.TransientRetry.ShouldNotBeNull();
        retryDetails.ShouldSatisfyAllConditions(
            () => retryDetails.IsExhausted.ShouldBeFalse(),
            () => retryDetails.AttemptNumber.ShouldBe(1),
            () => retryDetails.MaxAttempts.ShouldBe(2),
            () => retryDetails.NextAttemptDueAt.ShouldNotBeNull()
                .ShouldBe(failedAt + TimeSpan.FromMinutes(1), tolerance: TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public async Task WhenTransientFailedIssueExhaustsRetries_ReturnsExhaustedBlock()
    {
        // Arrange
        DetectedIssue detected = await SaveDetectedIssueAsync();
        FreshQueuedIssue queued = detected.Enqueue();
        await _dbContext.TransitionAsync(detected, queued, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);

        WorkerRunId workerRunId = WorkerRunId.New();
        InProgressIssue inProgress = queued.Claim(workerRunId, DateTimeOffset.UtcNow);
        await _dbContext.TransitionAsync(queued, inProgress, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);

        FailedIssue failed = inProgress.MarkFailed(
            "Transient API error",
            DateTimeOffset.UtcNow,
            FailureCategory.TransientApiError);
        await _dbContext.TransitionAsync(inProgress, failed, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // consecutiveRuns at cap — exhausted
        NullWorkerRunQueries stubRunQueries = new(consecutiveTransientRuns: 2);
        IIssueQueries sut = new IssueQueries(
            _dbContext,
            _slugQueries,
            new NullRepositoryEligibilityQuery(),
            stubRunQueries,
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

        // Act
        Result<IssueDetail> result = await sut.GetIssueDetailAsync(
            failed.Id,
            TestContext.Current.CancellationToken);

        // Assert
        IssueDetail detail = result.ShouldBeOfType<Result<IssueDetail>.Success>().Value;
        IssueStateDetails stateDetails = detail.StateDetails.ShouldNotBeNull();
        TransientRetryDetails retryDetails = stateDetails.TransientRetry.ShouldNotBeNull();
        retryDetails.ShouldSatisfyAllConditions(
            () => retryDetails.IsExhausted.ShouldBeTrue(),
            () => retryDetails.AttemptNumber.ShouldBe(2),
            () => retryDetails.MaxAttempts.ShouldBe(2),
            () => retryDetails.NextAttemptDueAt.ShouldBeNull());
    }

    [Fact]
    public async Task WhenNonTransientFailedIssue_TransientRetryIsNull()
    {
        // Arrange
        DetectedIssue detected = await SaveDetectedIssueAsync();
        FreshQueuedIssue queued = detected.Enqueue();
        await _dbContext.TransitionAsync(detected, queued, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);

        WorkerRunId workerRunId = WorkerRunId.New();
        InProgressIssue inProgress = queued.Claim(workerRunId, DateTimeOffset.UtcNow);
        await _dbContext.TransitionAsync(queued, inProgress, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);

        FailedIssue failed = inProgress.MarkFailed(
            "Container exited non-zero",
            DateTimeOffset.UtcNow,
            FailureCategory.NonZeroExit);
        await _dbContext.TransitionAsync(inProgress, failed, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        NullWorkerRunQueries stubRunQueries = new(consecutiveTransientRuns: 1);
        IIssueQueries sut = new IssueQueries(
            _dbContext,
            _slugQueries,
            new NullRepositoryEligibilityQuery(),
            stubRunQueries,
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

        // Act
        Result<IssueDetail> result = await sut.GetIssueDetailAsync(
            failed.Id,
            TestContext.Current.CancellationToken);

        // Assert
        IssueDetail detail = result.ShouldBeOfType<Result<IssueDetail>.Success>().Value;
        IssueStateDetails stateDetails = detail.StateDetails.ShouldNotBeNull();
        stateDetails.TransientRetry.ShouldBeNull();
    }

    [Fact]
    public async Task WhenTransientContinuableFailedIssueHasAttemptsRemaining_ReturnsTransientRetryBlock()
    {
        // Arrange
        DetectedIssue detected = await SaveDetectedIssueAsync();
        FreshQueuedIssue queued = detected.Enqueue();
        await _dbContext.TransitionAsync(detected, queued, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);

        WorkerRunId workerRunId = WorkerRunId.New();
        InProgressIssue inProgress = queued.Claim(workerRunId, DateTimeOffset.UtcNow);
        await _dbContext.TransitionAsync(queued, inProgress, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);

        DateTimeOffset failedAt = DateTimeOffset.UtcNow;
        ContinuableFailedIssue continuableFailed = inProgress.MarkContinuableFailed(
            branchName: "feat/issue-1",
            failureReason: "Transient API error",
            failureCategory: FailureCategory.TransientApiError,
            failedAt: failedAt);
        await _dbContext.TransitionAsync(inProgress, continuableFailed, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // 1 consecutive transient run = attempt number 1, attempts remaining
        NullWorkerRunQueries stubRunQueries = new(consecutiveTransientRuns: 1);
        IIssueQueries sut = new IssueQueries(
            _dbContext,
            _slugQueries,
            new NullRepositoryEligibilityQuery(),
            stubRunQueries,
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

        // Act
        Result<IssueDetail> result = await sut.GetIssueDetailAsync(
            continuableFailed.Id,
            TestContext.Current.CancellationToken);

        // Assert
        IssueDetail detail = result.ShouldBeOfType<Result<IssueDetail>.Success>().Value;
        detail.State.ShouldBe("continuable_failed");
        IssueStateDetails stateDetails = detail.StateDetails.ShouldNotBeNull();
        TransientRetryDetails retryDetails = stateDetails.TransientRetry.ShouldNotBeNull();
        retryDetails.ShouldSatisfyAllConditions(
            () => retryDetails.IsExhausted.ShouldBeFalse(),
            () => retryDetails.AttemptNumber.ShouldBe(1),
            () => retryDetails.MaxAttempts.ShouldBe(2),
            () => retryDetails.NextAttemptDueAt.ShouldNotBeNull()
                .ShouldBe(failedAt + TimeSpan.FromMinutes(1), tolerance: TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public async Task WhenTransientFailedIssueHasZeroConsecutiveRuns_TransientRetryIsNull()
    {
        // Arrange
        DetectedIssue detected = await SaveDetectedIssueAsync();
        FreshQueuedIssue queued = detected.Enqueue();
        await _dbContext.TransitionAsync(detected, queued, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);

        WorkerRunId workerRunId = WorkerRunId.New();
        InProgressIssue inProgress = queued.Claim(workerRunId, DateTimeOffset.UtcNow);
        await _dbContext.TransitionAsync(queued, inProgress, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);

        FailedIssue failed = inProgress.MarkFailed(
            "Transient API error",
            DateTimeOffset.UtcNow,
            FailureCategory.TransientApiError);
        await _dbContext.TransitionAsync(inProgress, failed, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Worker-run row not yet visible — consecutive run count is 0
        IIssueQueries sut = new IssueQueries(
            _dbContext,
            _slugQueries,
            new NullRepositoryEligibilityQuery(),
            new NullWorkerRunQueries(consecutiveTransientRuns: 0),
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

        // Act
        Result<IssueDetail> result = await sut.GetIssueDetailAsync(
            failed.Id,
            TestContext.Current.CancellationToken);

        // Assert
        IssueDetail detail = result.ShouldBeOfType<Result<IssueDetail>.Success>().Value;
        IssueStateDetails stateDetails = detail.StateDetails.ShouldNotBeNull();
        stateDetails.TransientRetry.ShouldBeNull();
    }

    [Fact]
    public async Task WhenTransientContinuableFailedIssueExhaustsRetries_ReturnsExhaustedBlock()
    {
        // Arrange
        DetectedIssue detected = await SaveDetectedIssueAsync();
        FreshQueuedIssue queued = detected.Enqueue();
        await _dbContext.TransitionAsync(detected, queued, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);

        WorkerRunId workerRunId = WorkerRunId.New();
        InProgressIssue inProgress = queued.Claim(workerRunId, DateTimeOffset.UtcNow);
        await _dbContext.TransitionAsync(queued, inProgress, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);

        ContinuableFailedIssue continuableFailed = inProgress.MarkContinuableFailed(
            branchName: "feat/issue-1",
            failureReason: "Transient API error",
            failureCategory: FailureCategory.TransientApiError,
            failedAt: DateTimeOffset.UtcNow);
        await _dbContext.TransitionAsync(inProgress, continuableFailed, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // consecutiveRuns at cap — exhausted
        NullWorkerRunQueries stubRunQueries = new(consecutiveTransientRuns: 2);
        IIssueQueries sut = new IssueQueries(
            _dbContext,
            _slugQueries,
            new NullRepositoryEligibilityQuery(),
            stubRunQueries,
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

        // Act
        Result<IssueDetail> result = await sut.GetIssueDetailAsync(
            continuableFailed.Id,
            TestContext.Current.CancellationToken);

        // Assert
        IssueDetail detail = result.ShouldBeOfType<Result<IssueDetail>.Success>().Value;
        detail.State.ShouldBe("continuable_failed");
        IssueStateDetails stateDetails = detail.StateDetails.ShouldNotBeNull();
        TransientRetryDetails retryDetails = stateDetails.TransientRetry.ShouldNotBeNull();
        retryDetails.ShouldSatisfyAllConditions(
            () => retryDetails.IsExhausted.ShouldBeTrue(),
            () => retryDetails.AttemptNumber.ShouldBe(2),
            () => retryDetails.MaxAttempts.ShouldBe(2),
            () => retryDetails.NextAttemptDueAt.ShouldBeNull());
    }

    private async Task<TransientRetryDetails?> GetTransientRetryAsync(Issue issue, int consecutiveTransientRuns)
    {
        _dbContext.Set<Issue>().Add(issue);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();
        IIssueQueries sut = new IssueQueries(
            _dbContext,
            _slugQueries,
            new NullRepositoryEligibilityQuery(),
            new NullWorkerRunQueries(consecutiveTransientRuns),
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

        Result<IssueDetail> result = await sut.GetIssueDetailAsync(issue.Id, TestContext.Current.CancellationToken);

        return result.ShouldBeOfType<Result<IssueDetail>.Success>().Value.StateDetails.ShouldNotBeNull().TransientRetry;
    }

    [Fact]
    public async Task WhenProviderUnreachableFailedIssueHasAttemptsRemaining_ReturnsItsOwnSchedule()
    {
        // Arrange
        DateTimeOffset failedAt = DateTimeOffset.UtcNow;
        FailedIssue failed = new IssueBuilder()
            .WithMonitoredRepositoryId(RepositoryId)
            .WithFailureCategory(FailureCategory.ProviderUnreachable)
            .WithFailedAt(failedAt)
            .Failed();

        // Act
        TransientRetryDetails? retry = await GetTransientRetryAsync(failed, consecutiveTransientRuns: 2);

        // Assert
        TransientRetryDetails retryDetails = retry.ShouldNotBeNull();
        retryDetails.ShouldSatisfyAllConditions(
            () => retryDetails.IsExhausted.ShouldBeFalse(),
            () => retryDetails.AttemptNumber.ShouldBe(2),
            () => retryDetails.MaxAttempts.ShouldBe(5),
            () => retryDetails.NextAttemptDueAt.ShouldNotBeNull()
                .ShouldBe(failedAt + TimeSpan.FromMinutes(4), tolerance: TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public async Task WhenProviderUnreachableFailedIssueReachesItsMaximum_ReturnsExhaustedBlock()
    {
        // Arrange
        FailedIssue failed = new IssueBuilder()
            .WithMonitoredRepositoryId(RepositoryId)
            .WithFailureCategory(FailureCategory.ProviderUnreachable)
            .WithFailedAt(DateTimeOffset.UtcNow)
            .Failed();

        // Act
        TransientRetryDetails? retry = await GetTransientRetryAsync(failed, consecutiveTransientRuns: 5);

        // Assert
        TransientRetryDetails retryDetails = retry.ShouldNotBeNull();
        retryDetails.ShouldSatisfyAllConditions(
            () => retryDetails.IsExhausted.ShouldBeTrue(),
            () => retryDetails.MaxAttempts.ShouldBe(5),
            () => retryDetails.NextAttemptDueAt.ShouldBeNull());
    }

    [Fact]
    public async Task WhenTransientRevisionFailedIssueHasAttemptsRemaining_ReturnsTransientRetryBlock()
    {
        // Arrange
        DateTimeOffset failedAt = DateTimeOffset.UtcNow;
        RevisionFailedIssue revisionFailed = new IssueBuilder()
            .WithMonitoredRepositoryId(RepositoryId)
            .WithFailureCategory(FailureCategory.ProviderUnreachable)
            .WithFailedAt(failedAt)
            .RevisionFailed();

        // Act
        TransientRetryDetails? retry = await GetTransientRetryAsync(revisionFailed, consecutiveTransientRuns: 1);

        // Assert
        TransientRetryDetails retryDetails = retry.ShouldNotBeNull();
        retryDetails.ShouldSatisfyAllConditions(
            () => retryDetails.IsExhausted.ShouldBeFalse(),
            () => retryDetails.AttemptNumber.ShouldBe(1),
            () => retryDetails.MaxAttempts.ShouldBe(5),
            () => retryDetails.NextAttemptDueAt.ShouldNotBeNull()
                .ShouldBe(failedAt + TimeSpan.FromMinutes(2), tolerance: TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public async Task WhenRevisionFailedIssueIsNotAutoRetryable_TransientRetryIsNull()
    {
        // Arrange
        RevisionFailedIssue revisionFailed = new IssueBuilder()
            .WithMonitoredRepositoryId(RepositoryId)
            .WithFailureCategory(FailureCategory.NonZeroExit)
            .WithFailedAt(DateTimeOffset.UtcNow)
            .RevisionFailed();

        // Act
        TransientRetryDetails? retry = await GetTransientRetryAsync(revisionFailed, consecutiveTransientRuns: 1);

        // Assert
        retry.ShouldBeNull();
    }

    [Fact]
    public async Task WhenReviewIssueWithPassedOutcome_ReturnsPassedChecksOutcomeInStateDetails()
    {
        // Arrange
        DetectedIssue detected = await SaveDetectedIssueAsync();
        FreshQueuedIssue queued = detected.Enqueue();
        await _dbContext.TransitionAsync(detected, queued, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);

        InProgressIssue inProgress = queued.Claim(WorkerRunId.New(), DateTimeOffset.UtcNow);
        await _dbContext.TransitionAsync(queued, inProgress, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);

        ChecksPendingIssue checksPending = inProgress.MarkRebasePending(
            "feat/issue-1",
            "https://github.com/owner/repo/pull/42",
            DateTimeOffset.UtcNow.AddDays(1),
            DateTimeOffset.UtcNow)
            .MarkChecksPending(new RebaseOutcome.UpToDate(), DateTimeOffset.UtcNow);
        await _dbContext.TransitionAsync(inProgress, checksPending, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);

        ReviewIssue review = checksPending.ToReviewMarkedReady(new ChecksOutcome.Passed(), "0a1b2c3d", DateTimeOffset.UtcNow);
        await _dbContext.TransitionAsync(checksPending, review, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        Result<IssueDetail> result = await _sut.GetIssueDetailAsync(
            review.Id,
            TestContext.Current.CancellationToken);

        // Assert
        IssueDetail detail = result.ShouldBeOfType<Result<IssueDetail>.Success>().Value;
        detail.State.ShouldBe("review");
        IssueStateDetails stateDetails = detail.StateDetails.ShouldNotBeNull();
        stateDetails.ShouldSatisfyAllConditions(
            () => stateDetails.ChecksOutcome.ShouldBe("passed"),
            () => stateDetails.FailingChecks.ShouldBeNull());
    }

    [Fact]
    public async Task WhenReviewIssueWithStillFailingOutcome_ReturnsOutcomeAndFailingChecksInStateDetails()
    {
        // Arrange
        DetectedIssue detected = await SaveDetectedIssueAsync();
        FreshQueuedIssue queued = detected.Enqueue();
        await _dbContext.TransitionAsync(detected, queued, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);

        InProgressIssue inProgress = queued.Claim(WorkerRunId.New(), DateTimeOffset.UtcNow);
        await _dbContext.TransitionAsync(queued, inProgress, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);

        ChecksPendingIssue checksPending = inProgress.MarkRebasePending(
            "feat/issue-1",
            "https://github.com/owner/repo/pull/42",
            DateTimeOffset.UtcNow.AddDays(1),
            DateTimeOffset.UtcNow)
            .MarkChecksPending(new RebaseOutcome.UpToDate(), DateTimeOffset.UtcNow);
        await _dbContext.TransitionAsync(inProgress, checksPending, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);

        IReadOnlyList<FailingCheck> failingChecks =
        [
            new FailingCheck("CI / build", "failure", "https://github.com/owner/repo/actions/runs/1"),
        ];
        ReviewIssue review = checksPending.ToReviewMarkedReady(new ChecksOutcome.StillFailing(failingChecks), "0a1b2c3d", DateTimeOffset.UtcNow);
        await _dbContext.TransitionAsync(checksPending, review, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        Result<IssueDetail> result = await _sut.GetIssueDetailAsync(
            review.Id,
            TestContext.Current.CancellationToken);

        // Assert
        IssueDetail detail = result.ShouldBeOfType<Result<IssueDetail>.Success>().Value;
        IssueStateDetails stateDetails = detail.StateDetails.ShouldNotBeNull();
        stateDetails.ChecksOutcome.ShouldBe("still_failing");
        IReadOnlyList<FailingCheck> returnedChecks = stateDetails.FailingChecks.ShouldNotBeNull();
        returnedChecks.Count.ShouldBe(1);
        returnedChecks[0].ShouldSatisfyAllConditions(
            () => returnedChecks[0].Name.ShouldBe("CI / build"),
            () => returnedChecks[0].Conclusion.ShouldBe("failure"),
            () => returnedChecks[0].DetailsUrl.ShouldBe("https://github.com/owner/repo/actions/runs/1"));
    }

    [Fact]
    public async Task WhenReviewIssueWithInfrastructureFailedOutcome_ReturnsOutcomeAndFailingChecksInStateDetails()
    {
        // Arrange
        DetectedIssue detected = await SaveDetectedIssueAsync();
        FreshQueuedIssue queued = detected.Enqueue();
        await _dbContext.TransitionAsync(detected, queued, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);

        InProgressIssue inProgress = queued.Claim(WorkerRunId.New(), DateTimeOffset.UtcNow);
        await _dbContext.TransitionAsync(queued, inProgress, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);

        ChecksPendingIssue checksPending = inProgress.MarkRebasePending(
            "feat/issue-1",
            "https://gitlab.com/group/project/-/merge_requests/42",
            DateTimeOffset.UtcNow.AddDays(1),
            DateTimeOffset.UtcNow)
            .MarkChecksPending(new RebaseOutcome.UpToDate(), DateTimeOffset.UtcNow);
        await _dbContext.TransitionAsync(inProgress, checksPending, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);

        FailingCheck failingCheck = new(
            "build", "ci_quota_exceeded", "https://gitlab.com/group/project/-/jobs/1", IsInfrastructureFailure: true);
        ReviewIssue review = checksPending.ToReviewMarkedReady(
            new ChecksOutcome.InfrastructureFailed([failingCheck]), "0a1b2c3d", DateTimeOffset.UtcNow);
        await _dbContext.TransitionAsync(checksPending, review, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        Result<IssueDetail> result = await _sut.GetIssueDetailAsync(
            review.Id,
            TestContext.Current.CancellationToken);

        // Assert
        IssueStateDetails stateDetails = result.ShouldBeOfType<Result<IssueDetail>.Success>().Value
            .StateDetails.ShouldNotBeNull();
        stateDetails.ShouldSatisfyAllConditions(
            () => stateDetails.ChecksOutcome.ShouldBe("infrastructure_failed"),
            () => stateDetails.FailingChecks.ShouldNotBeNull().ShouldBe([failingCheck]));
    }

    [Fact]
    public async Task WhenChecksPendingIssueExists_ReturnsStateDetailsWithChecksPendingFields()
    {
        // Arrange
        DetectedIssue detected = await SaveDetectedIssueAsync();
        FreshQueuedIssue queued = detected.Enqueue();
        await _dbContext.TransitionAsync(detected, queued, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);

        WorkerRunId workerRunId = WorkerRunId.New();
        InProgressIssue inProgress = queued.Claim(workerRunId, DateTimeOffset.UtcNow);
        await _dbContext.TransitionAsync(queued, inProgress, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);

        DateTimeOffset feedbackCutoffAt = DateTimeOffset.UtcNow.AddDays(1);
        ChecksPendingIssue checksPending = inProgress.MarkRebasePending(
            "feat/issue-1",
            "https://github.com/owner/repo/pull/42",
            feedbackCutoffAt,
            DateTimeOffset.UtcNow)
            .MarkChecksPending(new RebaseOutcome.UpToDate(), DateTimeOffset.UtcNow);
        await _dbContext.TransitionAsync(inProgress, checksPending, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        Result<IssueDetail> result = await _sut.GetIssueDetailAsync(
            checksPending.Id,
            TestContext.Current.CancellationToken);

        // Assert
        IssueDetail detail = result.ShouldBeOfType<Result<IssueDetail>.Success>().Value;
        detail.State.ShouldBe("checks_pending");
        IssueStateDetails stateDetails = detail.StateDetails.ShouldNotBeNull();
        stateDetails.ShouldSatisfyAllConditions(
            () => stateDetails.WorkerRunId.ShouldBe(workerRunId.Value),
            () => stateDetails.BranchName.ShouldBe("feat/issue-1"),
            () => stateDetails.FeedbackCutoffAt.ShouldNotBeNull()
                .ShouldBe(feedbackCutoffAt, tolerance: TimeSpan.FromSeconds(1)),
            () => stateDetails.ChecksOutcome.ShouldBeNull(),
            () => stateDetails.FailingChecks.ShouldBeNull(),
            () => stateDetails.ChecksPendingReason.ShouldBe("after_run"));
    }

    [Fact]
    public async Task WhenChecksPendingAfterHeadMoved_ReturnsHeadMovedReason()
    {
        // Arrange
        DetectedIssue detected = await SaveDetectedIssueAsync();
        FreshQueuedIssue queued = detected.Enqueue();
        await _dbContext.TransitionAsync(detected, queued, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);

        InProgressIssue inProgress = queued.Claim(WorkerRunId.New(), DateTimeOffset.UtcNow);
        await _dbContext.TransitionAsync(queued, inProgress, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);

        ReviewIssue review = await ReviewThroughChecksGateAsync(inProgress, DateTimeOffset.UtcNow);
        ChecksPendingIssue checksPending = review.RecheckAfterHeadMoved(DateTimeOffset.UtcNow);
        await _dbContext.TransitionAsync(review, checksPending, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        Result<IssueDetail> result = await _sut.GetIssueDetailAsync(
            checksPending.Id,
            TestContext.Current.CancellationToken);

        // Assert
        IssueDetail detail = result.ShouldBeOfType<Result<IssueDetail>.Success>().Value;
        detail.StateDetails.ShouldNotBeNull().ChecksPendingReason.ShouldBe("head_moved");
    }

    [Fact]
    public async Task WhenIssueIsNotChecksPending_ChecksPendingReasonIsNull()
    {
        // Arrange
        DetectedIssue detected = await SaveDetectedIssueAsync();
        FreshQueuedIssue queued = detected.Enqueue();
        await _dbContext.TransitionAsync(detected, queued, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);

        InProgressIssue inProgress = queued.Claim(WorkerRunId.New(), DateTimeOffset.UtcNow);
        await _dbContext.TransitionAsync(queued, inProgress, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);

        ReviewIssue review = await ReviewThroughChecksGateAsync(inProgress, DateTimeOffset.UtcNow);
        _dbContext.ChangeTracker.Clear();

        // Act
        Result<IssueDetail> result = await _sut.GetIssueDetailAsync(
            review.Id,
            TestContext.Current.CancellationToken);

        // Assert
        IssueDetail detail = result.ShouldBeOfType<Result<IssueDetail>.Success>().Value;
        detail.StateDetails.ShouldNotBeNull().ChecksPendingReason.ShouldBeNull();
    }

    [Fact]
    public async Task WhenTheIssueHasALatestReview_StateDetailsCarryItsReviewRunId()
    {
        // Arrange
        WorkerRunId reviewRunId = WorkerRunId.New();
        RevisionQueuedIssue findingsFix = new IssueBuilder()
            .WithWorkerRunId(reviewRunId)
            .RevisionQueuedFromReviewFindings();
        _dbContext.Set<Issue>().Add(findingsFix);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        Result<IssueDetail> result = await _sut.GetIssueDetailAsync(findingsFix.Id, TestContext.Current.CancellationToken);

        // Assert
        result.ShouldBeOfType<Result<IssueDetail>.Success>().Value.StateDetails.ShouldNotBeNull()
            .ReviewRunId.ShouldBe(reviewRunId.Value);
    }

    [Fact]
    public async Task WhenAReviewQueuedIssueHasALatestReview_StateDetailsCarryItsReviewRunId()
    {
        // Arrange
        WorkerRunId reviewRunId = WorkerRunId.New();
        ReviewInProgressIssue reviewing = new IssueBuilder().WithWorkerRunId(reviewRunId).ReviewInProgress();
        RebasePendingIssue beforeReady = (RebasePendingIssue)reviewing.ResolveVerdict(
            ReviewVerdictOutcome.ApprovedForPerson,
            patchId: null,
            new RevisionTrigger.ReviewFindings([], [], ReviewTestsAssessment.Adequate, "Covered."),
            DateTimeOffset.UtcNow);
        ReviewIssue review = (ReviewIssue)beforeReady.MarkedReady().ResolveRebase(new RebaseOutcome.UpToDate(), DateTimeOffset.UtcNow);
        ReviewQueuedIssue requeued = (ReviewQueuedIssue)review
            .RecheckAfterHeadMoved(DateTimeOffset.UtcNow)
            .ResolveVerdict(new ChecksOutcome.Passed(), autoMerge: false, reviewPullRequests: true, headSha: "abc1234", DateTimeOffset.UtcNow);
        _dbContext.Set<Issue>().Add(requeued);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        Result<IssueDetail> result = await _sut.GetIssueDetailAsync(requeued.Id, TestContext.Current.CancellationToken);

        // Assert
        result.ShouldBeOfType<Result<IssueDetail>.Success>().Value.StateDetails.ShouldNotBeNull()
            .ReviewRunId.ShouldBe(reviewRunId.Value);
    }

    [Fact]
    public async Task WhenTheIssueHasNoLatestReview_StateDetailsCarryNoReviewRunId()
    {
        // Arrange
        ReviewIssue review = new IssueBuilder().Review();
        _dbContext.Set<Issue>().Add(review);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        Result<IssueDetail> result = await _sut.GetIssueDetailAsync(review.Id, TestContext.Current.CancellationToken);

        // Assert
        result.ShouldBeOfType<Result<IssueDetail>.Success>().Value.StateDetails.ShouldNotBeNull().ReviewRunId.ShouldBeNull();
    }

    [Fact]
    public async Task WhenReviewAfterSkippedReview_StateDetailsCarryReviewOutcomeAndReason()
    {
        // Arrange
        ReviewIssue review = new IssueBuilder().ReviewSkipped();
        _dbContext.Set<Issue>().Add(review);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        Result<IssueDetail> result = await _sut.GetIssueDetailAsync(review.Id, TestContext.Current.CancellationToken);

        // Assert
        IssueStateDetails stateDetails = result.ShouldBeOfType<Result<IssueDetail>.Success>().Value.StateDetails.ShouldNotBeNull();
        stateDetails.ShouldSatisfyAllConditions(
            () => stateDetails.ReviewOutcome.ShouldBe("skipped"),
            () => stateDetails.ReviewSkippedReason.ShouldBe("verdict_invalid"));
    }

    [Fact]
    public async Task WhenReviewAfterSkippedMerge_StateDetailsCarryMergeOutcomeAndReason()
    {
        // Arrange
        ReviewIssue review = new IssueBuilder()
            .MergePending()
            .ToReviewMarkedReady(new MergeOutcome.Skipped("unauthorized"), DateTimeOffset.UtcNow);
        _dbContext.Set<Issue>().Add(review);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        Result<IssueDetail> result = await _sut.GetIssueDetailAsync(review.Id, TestContext.Current.CancellationToken);

        // Assert
        IssueStateDetails stateDetails = result.ShouldBeOfType<Result<IssueDetail>.Success>().Value.StateDetails.ShouldNotBeNull();
        stateDetails.ShouldSatisfyAllConditions(
            () => stateDetails.MergeOutcome.ShouldBe("skipped"),
            () => stateDetails.MergeSkippedReason.ShouldBe("unauthorized"));
    }

    [Fact]
    public async Task WhenMergePending_DetailIsMergePendingWithBranch()
    {
        // Arrange
        MergePendingIssue mergePending = new IssueBuilder().WithBranchName("feat/5-merge").MergePending();
        _dbContext.Set<Issue>().Add(mergePending);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        Result<IssueDetail> result = await _sut.GetIssueDetailAsync(mergePending.Id, TestContext.Current.CancellationToken);

        // Assert
        IssueDetail detail = result.ShouldBeOfType<Result<IssueDetail>.Success>().Value;
        detail.State.ShouldBe("merge_pending");
        detail.StateDetails.ShouldNotBeNull().BranchName.ShouldBe("feat/5-merge");
    }
}
