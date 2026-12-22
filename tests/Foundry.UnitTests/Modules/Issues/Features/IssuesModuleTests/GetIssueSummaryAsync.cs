using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Issues.Features;
using Foundry.Modules.Issues.Features.Claiming;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Shared;
using Foundry.Shared.Infrastructure;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Features.IssuesModuleTests;

public sealed class GetIssueSummaryAsync : IAsyncDisposable
{
    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;
    private readonly StubMergeQueueQueries _mergeQueue = new();
    private readonly StubWorkerRunQueries _workerRunQueries;
    private readonly StubRepositorySlugQueries _slugQueries;
    private readonly IIssueQueries _sut;

    public GetIssueSummaryAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        DbContextOptions<FoundryDbContext> options = new DbContextOptionsBuilder<FoundryDbContext>()
            .UseSqlite(_connection)
            .Options;

        _dbContext = new FoundryDbContext(options);
        _dbContext.Database.EnsureCreated();
        _workerRunQueries = new StubWorkerRunQueries();
        _slugQueries = new StubRepositorySlugQueries();
        _sut = new IssueQueries(
            _dbContext,
            _slugQueries,
            new NullRepositoryEligibilityQuery(),
            _workerRunQueries,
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

    private async Task<DetectedIssue> CreateAndPersistDetectedIssueAsync(MonitoredRepositoryId repositoryId)
    {
        DetectedIssue issue = new IssueBuilder()
            .WithMonitoredRepositoryId(repositoryId)
            .Detected();

        _dbContext.Set<Issue>().Add(issue);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        return issue;
    }

    [Fact]
    public async Task WhenIssueDoesNotExist_ReturnsNull()
    {
        // Arrange
        IssueId unknownId = IssueId.New();

        // Act
        IssueSummary? result = await _sut.GetIssueSummaryAsync(unknownId, TestContext.Current.CancellationToken);

        // Assert
        result.ShouldBeNull();
    }

    [Fact]
    public async Task WhenRepositoryCoveredByGitLabCredential_SummaryCarriesSlugAndProviderType()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        _slugQueries.AddSlug(repositoryId, "group/project", "gitlab");
        DetectedIssue detected = await CreateAndPersistDetectedIssueAsync(repositoryId);

        // Act
        IssueSummary? result = await _sut.GetIssueSummaryAsync(detected.Id, TestContext.Current.CancellationToken);

        // Assert
        IssueSummary summary = result.ShouldNotBeNull();
        summary.ShouldSatisfyAllConditions(
            () => summary.RepositorySlug.ShouldBe("group/project"),
            () => summary.ProviderType.ShouldBe("gitlab"));
    }

    [Fact]
    public async Task WhenRepositoryHasNoDisplayInfo_SummaryHasEmptySlugAndNullProviderType()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        DetectedIssue detected = await CreateAndPersistDetectedIssueAsync(repositoryId);

        // Act
        IssueSummary? result = await _sut.GetIssueSummaryAsync(detected.Id, TestContext.Current.CancellationToken);

        // Assert
        IssueSummary summary = result.ShouldNotBeNull();
        summary.ShouldSatisfyAllConditions(
            () => summary.RepositorySlug.ShouldBe(string.Empty),
            () => summary.ProviderType.ShouldBeNull());
    }

    [Theory]
    [InlineData(WorkerRunPhase.Publishing, "publishing")]
    [InlineData(WorkerRunPhase.Retrying, "retrying")]
    [InlineData(WorkerRunPhase.Held, "held")]
    public async Task WhenInProgressRunIsPublishing_SummaryCarriesThePublishPhase(
        WorkerRunPhase phase,
        string expected)
    {
        // Arrange
        InProgressIssue inProgress = new IssueBuilder().InProgress();
        _dbContext.Set<Issue>().Add(inProgress);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _workerRunQueries.SetRunPhase(inProgress.Id.Value, phase);

        // Act
        IssueSummary? result = await _sut.GetIssueSummaryAsync(inProgress.Id, TestContext.Current.CancellationToken);

        // Assert
        result.ShouldNotBeNull().PublishPhase.ShouldBe(expected);
    }

    [Fact]
    public async Task WhenRevisionRunIsPublishing_SummaryCarriesThePublishPhase()
    {
        // Arrange
        RevisionInProgressIssue revision = new IssueBuilder().RevisionInProgress();
        _dbContext.Set<Issue>().Add(revision);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _workerRunQueries.SetRunPhase(revision.Id.Value, WorkerRunPhase.Publishing);

        // Act
        IssueSummary? result = await _sut.GetIssueSummaryAsync(revision.Id, TestContext.Current.CancellationToken);

        // Assert
        result.ShouldNotBeNull().PublishPhase.ShouldBe("publishing");
    }

    [Fact]
    public async Task WhenIssueIsNotWorking_SummaryHasNoPublishPhase()
    {
        // Arrange
        PublishFailedIssue publishFailed = new IssueBuilder().PublishFailed();
        _dbContext.Set<Issue>().Add(publishFailed);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _workerRunQueries.SetRunPhase(publishFailed.Id.Value, WorkerRunPhase.Retrying);

        // Act
        IssueSummary? result = await _sut.GetIssueSummaryAsync(publishFailed.Id, TestContext.Current.CancellationToken);

        // Assert
        IssueSummary summary = result.ShouldNotBeNull();
        summary.ShouldSatisfyAllConditions(
            () => summary.State.ShouldBe("publish_failed"),
            () => summary.PublishPhase.ShouldBeNull());
    }

    [Fact]
    public async Task WhenActiveListHasAPublishingRun_ItsSummaryCarriesThePublishPhase()
    {
        // Arrange
        InProgressIssue inProgress = new IssueBuilder().InProgress();
        _dbContext.Set<Issue>().Add(inProgress);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _workerRunQueries.SetRunPhase(inProgress.Id.Value, WorkerRunPhase.Retrying);

        // Act
        IReadOnlyList<IssueSummary> result = await _sut.GetActiveIssueSummariesAsync(
            null,
            null,
            TestContext.Current.CancellationToken);

        // Assert
        result.ShouldHaveSingleItem().PublishPhase.ShouldBe("retrying");
    }

    [Fact]
    public async Task WhenRunIsStarting_SummaryHasNoPublishPhase()
    {
        // Arrange
        InProgressIssue inProgress = new IssueBuilder().InProgress();
        _dbContext.Set<Issue>().Add(inProgress);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _workerRunQueries.SetRunPhase(inProgress.Id.Value, WorkerRunPhase.Starting);

        // Act
        IssueSummary? result = await _sut.GetIssueSummaryAsync(inProgress.Id, TestContext.Current.CancellationToken);

        // Assert
        IssueSummary summary = result.ShouldNotBeNull();
        summary.ShouldSatisfyAllConditions(
            () => summary.State.ShouldBe("in_progress"),
            () => summary.PublishPhase.ShouldBeNull());
    }

    [Fact]
    public async Task AsksForTheRunPhaseOfEveryWorkingIssueOnly()
    {
        // Arrange
        InProgressIssue inProgress = new IssueBuilder().InProgress();
        RevisionInProgressIssue revision = new IssueBuilder().RevisionInProgress();
        TriageInProgressIssue triage = new IssueBuilder().TriageInProgress();
        ReviewInProgressIssue review = new IssueBuilder().ReviewInProgress();
        PublishFailedIssue publishFailed = new IssueBuilder().PublishFailed();
        _dbContext.Set<Issue>().AddRange(inProgress, revision, triage, review, publishFailed);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        // Act
        await _sut.GetActiveIssueSummariesAsync(null, null, TestContext.Current.CancellationToken);

        // Assert
        _workerRunQueries.AskedRunPhaseIssueIds.ShouldBe(
            [inProgress.Id.Value, revision.Id.Value, triage.Id.Value, review.Id.Value],
            ignoreOrder: true);
    }

    [Theory]
    [InlineData("review", "merge")]
    [InlineData("merge_pending", "merge")]
    [InlineData("rebase_pending", "implement")]
    [InlineData("completed", "done")]
    public async Task WhenInState_SummaryCarriesTheStateStage(string state, string expectedStage)
    {
        // Arrange
        Issue issue = BuildState(new IssueBuilder(), state);
        _dbContext.Set<Issue>().Add(issue);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        IssueSummary? result = await _sut.GetIssueSummaryAsync(issue.Id, TestContext.Current.CancellationToken);

        // Assert
        result.ShouldNotBeNull().Stage.ShouldBe(expectedStage);
    }

    [Fact]
    public async Task WhenDetected_SummaryIsInTriageAwaitingDispatch()
    {
        // Arrange
        DetectedIssue detected = await CreateAndPersistDetectedIssueAsync(MonitoredRepositoryId.New());

        // Act
        IssueSummary? result = await _sut.GetIssueSummaryAsync(detected.Id, TestContext.Current.CancellationToken);

        // Assert
        IssueSummary summary = result.ShouldNotBeNull();
        summary.ShouldSatisfyAllConditions(
            () => summary.Stage.ShouldBe("triage"),
            () => summary.NeedsAction.ShouldBeFalse(),
            () => summary.AwaitsDispatch.ShouldBeTrue());
    }

    [Fact]
    public async Task WhenSummarised_CarriesTheMonitoredRepositoryId()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        DetectedIssue detected = await CreateAndPersistDetectedIssueAsync(repositoryId);

        // Act
        IssueSummary? result = await _sut.GetIssueSummaryAsync(detected.Id, TestContext.Current.CancellationToken);

        // Assert
        result.ShouldNotBeNull().RepositoryId.ShouldBe(repositoryId.Value);
    }

    [Theory]
    [InlineData("blocked", true)]
    [InlineData("triage_blocked", true)]
    [InlineData("queued", false)]
    [InlineData("review", false)]
    public async Task WhenInState_SummaryCarriesWhetherItWaitsOnBlockers(string state, bool expected)
    {
        // Arrange
        Issue issue = state switch
        {
            "blocked" => new IssueBuilder().WithBlockedBy([2]).TriageFailed().SkipTriage(DateTimeOffset.UtcNow),
            "triage_blocked" => new IssueBuilder().TriageBlocked([2]),
            "queued" => new IssueBuilder().FreshQueued(),
            _ => BuildState(new IssueBuilder(), state),
        };
        _dbContext.Set<Issue>().Add(issue);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        IssueSummary? result = await _sut.GetIssueSummaryAsync(issue.Id, TestContext.Current.CancellationToken);

        // Assert
        result.ShouldNotBeNull().WaitsOnBlockers.ShouldBe(expected);
    }

    [Theory]
    [InlineData("review")]
    [InlineData("revision_in_progress")]
    [InlineData("completed")]
    public async Task WhenPersistedAndReadBack_SummaryCarriesTheTimeTheStateWasEntered(string state)
    {
        // Arrange
        DateTimeOffset transitionedAt = new(2026, 11, 12, 16, 30, 15, 123, TimeSpan.Zero);
        Issue issue = BuildState(
            new IssueBuilder()
                .WithDetectedAt(transitionedAt.AddDays(-3))
                .WithTransitionedAt(transitionedAt)
                .WithCompletedAt(transitionedAt),
            state);
        _dbContext.Set<Issue>().Add(issue);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        IssueSummary? result = await _sut.GetIssueSummaryAsync(issue.Id, TestContext.Current.CancellationToken);

        // Assert
        result.ShouldNotBeNull().EnteredStateAt.ShouldBe(transitionedAt);
    }

    [Fact]
    public async Task WhenClaimedThroughTheDatabase_SummaryCarriesTheFirstClaimTime()
    {
        // Arrange
        DateTimeOffset claimedAt = new(2026, 11, 10, 13, 0, 0, 250, TimeSpan.Zero);
        TriageQueuedIssue queued = new IssueBuilder().TriageQueued();
        _dbContext.Set<Issue>().Add(queued);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        TriageInProgressIssue triaging = queued.Claim(WorkerRunId.New(), claimedAt);
        await _dbContext.TransitionAsync(queued, triaging, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        IssueSummary? result = await _sut.GetIssueSummaryAsync(triaging.Id, TestContext.Current.CancellationToken);

        // Assert
        result.ShouldNotBeNull().StartedAt.ShouldBe(claimedAt);
    }

    [Fact]
    public async Task WhenNeverClaimed_SummaryHasNoStartTime()
    {
        // Arrange
        DetectedIssue detected = await CreateAndPersistDetectedIssueAsync(MonitoredRepositoryId.New());
        _dbContext.ChangeTracker.Clear();

        // Act
        IssueSummary? result = await _sut.GetIssueSummaryAsync(detected.Id, TestContext.Current.CancellationToken);

        // Assert
        result.ShouldNotBeNull().StartedAt.ShouldBeNull();
    }

    [Fact]
    public async Task WhenTransitionedThroughTheDatabase_SummaryCarriesTheNewStateEntryTime()
    {
        // Arrange
        DateTimeOffset claimedAt = new(2026, 11, 10, 13, 0, 0, TimeSpan.Zero);
        DetectedIssue detected = await CreateAndPersistDetectedIssueAsync(MonitoredRepositoryId.New());
        FreshQueuedIssue queued = detected.Enqueue();
        await _dbContext.TransitionAsync(detected, queued, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);
        InProgressIssue inProgress = queued.Claim(WorkerRunId.New(), claimedAt);
        await _dbContext.TransitionAsync(queued, inProgress, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        IssueSummary? result = await _sut.GetIssueSummaryAsync(inProgress.Id, TestContext.Current.CancellationToken);

        // Assert
        result.ShouldNotBeNull().EnteredStateAt.ShouldBe(claimedAt);
    }

    [Fact]
    public async Task WhenReview_SummaryNeedsAction()
    {
        // Arrange
        ReviewIssue review = new IssueBuilder().Review();
        _dbContext.Set<Issue>().Add(review);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        // Act
        IssueSummary? result = await _sut.GetIssueSummaryAsync(review.Id, TestContext.Current.CancellationToken);

        // Assert
        IssueSummary summary = result.ShouldNotBeNull();
        summary.ShouldSatisfyAllConditions(
            () => summary.NeedsAction.ShouldBeTrue(),
            () => summary.AwaitsDispatch.ShouldBeFalse());
    }

    [Theory]
    [InlineData("rebase_pending", "rebase")]
    [InlineData("checks_pending", "checks")]
    [InlineData("merge_pending", "merge")]
    public async Task WhenFoundryCodeRunsTheState_SummaryCurrentStepIsThatStepRunning(string state, string expectedStep)
    {
        // Arrange
        Issue issue = BuildState(new IssueBuilder(), state);
        _dbContext.Set<Issue>().Add(issue);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        IssueSummary? result = await _sut.GetIssueSummaryAsync(issue.Id, TestContext.Current.CancellationToken);

        // Assert
        result.ShouldNotBeNull().Lifecycle.ShouldNotBeNull().Single(l => l.Status == LifecycleStepInfo.CurrentStatus)
            .ShouldBe(new LifecycleStepInfo(expectedStep, "code", "current", "running"));
    }

    [Theory]
    [InlineData(WorkerRunPhase.Publishing, "running")]
    [InlineData(WorkerRunPhase.Retrying, "retrying")]
    [InlineData(WorkerRunPhase.Held, "waiting")]
    public async Task WhenRunIsPublishing_SummaryCurrentStepIsPublish(
        WorkerRunPhase phase,
        string expectedPhase)
    {
        // Arrange
        InProgressIssue inProgress = new IssueBuilder().InProgress();
        _dbContext.Set<Issue>().Add(inProgress);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _workerRunQueries.SetRunPhase(inProgress.Id.Value, phase);

        // Act
        IssueSummary? result = await _sut.GetIssueSummaryAsync(inProgress.Id, TestContext.Current.CancellationToken);

        // Assert
        result.ShouldNotBeNull().Lifecycle.ShouldNotBeNull().Single(l => l.Status == LifecycleStepInfo.CurrentStatus)
            .ShouldBe(new LifecycleStepInfo("publish", "code", "current", expectedPhase));
    }

    [Fact]
    public async Task WhenInProgressRunIsNotPublishing_SummaryCurrentStepIsImplement()
    {
        // Arrange
        InProgressIssue inProgress = new IssueBuilder().InProgress();
        _dbContext.Set<Issue>().Add(inProgress);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        // Act
        IssueSummary? result = await _sut.GetIssueSummaryAsync(inProgress.Id, TestContext.Current.CancellationToken);

        // Assert
        result.ShouldNotBeNull().Lifecycle.ShouldNotBeNull().Single(l => l.Status == LifecycleStepInfo.CurrentStatus).Step.ShouldBe("implement");
    }

    [Fact]
    public async Task WhenIssueHasNoWorkerRuns_RunStatsIsNull()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        DetectedIssue issue = await CreateAndPersistDetectedIssueAsync(repositoryId);

        // Act
        IssueSummary? result = await _sut.GetIssueSummaryAsync(issue.Id, TestContext.Current.CancellationToken);

        // Assert
        result.ShouldNotBeNull();
        result.RunStats.ShouldBeNull();
    }

    [Fact]
    public async Task WhenIssueHasWorkerRuns_RunStatsIsPopulated()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        DetectedIssue issue = await CreateAndPersistDetectedIssueAsync(repositoryId);

        RunAggregate aggregate = new(
            RunCount: 2,
            DurationMs: 3000L,
            NumTurns: 8,
            TotalCostUsd: 0.30m,
            InputTokens: new TokenTotal(1300L, KnownRunCount: 1, UnknownRunCount: 1),
            OutputTokens: new TokenTotal(500L, KnownRunCount: 2, UnknownRunCount: 0));

        _workerRunQueries.SetAggregate(issue.Id.Value, aggregate);

        // Act
        IssueSummary? result = await _sut.GetIssueSummaryAsync(issue.Id, TestContext.Current.CancellationToken);

        // Assert
        result.ShouldNotBeNull();
        RunStats stats = result.RunStats.ShouldNotBeNull();
        stats.ShouldSatisfyAllConditions(
            () => stats.RunCount.ShouldBe(2),
            () => stats.DurationMs.ShouldBe(3000L),
            () => stats.NumTurns.ShouldBe(8),
            () => stats.TotalCostUsd.ShouldBe(0.30m),
            () => stats.InputTokens.ShouldBe(new TokenTotal(1300L, KnownRunCount: 1, UnknownRunCount: 1)),
            () => stats.OutputTokens.ShouldBe(new TokenTotal(500L, KnownRunCount: 2, UnknownRunCount: 0)));
    }

    [Fact]
    public async Task WhenReviewIssue_ChecksOutcomeIsPopulatedOnSummary()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        DetectedIssue detected = await CreateAndPersistDetectedIssueAsync(repositoryId);
        FreshQueuedIssue queued = detected.Enqueue();
        await _dbContext.TransitionAsync(detected, queued, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);

        InProgressIssue inProgress = queued.Claim(WorkerRunId.New(), DateTimeOffset.UtcNow);
        await _dbContext.TransitionAsync(queued, inProgress, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);

        ChecksPendingIssue checksPending = inProgress.MarkRebasePending(
            "feat/1-test",
            "https://github.com/owner/repo/pull/1",
            DateTimeOffset.UtcNow.AddDays(1),
            DateTimeOffset.UtcNow)
            .MarkChecksPending(new RebaseOutcome.UpToDate(), DateTimeOffset.UtcNow);
        await _dbContext.TransitionAsync(inProgress, checksPending, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);

        ReviewIssue review = checksPending.ToReviewMarkedReady(new ChecksOutcome.Passed(), "0a1b2c3d", DateTimeOffset.UtcNow);
        await _dbContext.TransitionAsync(checksPending, review, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        IssueSummary? result = await _sut.GetIssueSummaryAsync(review.Id, TestContext.Current.CancellationToken);

        // Assert
        IssueSummary summary = result.ShouldNotBeNull();
        summary.State.ShouldBe("review");
        summary.ChecksOutcome.ShouldBe("passed");
    }

    [Fact]
    public async Task WhenChecksPendingIssue_PullRequestUrlIsPopulatedOnSummary()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        DetectedIssue detected = await CreateAndPersistDetectedIssueAsync(repositoryId);
        FreshQueuedIssue queued = detected.Enqueue();
        await _dbContext.TransitionAsync(detected, queued, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);

        InProgressIssue inProgress = queued.Claim(WorkerRunId.New(), DateTimeOffset.UtcNow);
        await _dbContext.TransitionAsync(queued, inProgress, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);

        const string ExpectedPrUrl = "https://github.com/owner/repo/pull/7";
        ChecksPendingIssue checksPending = inProgress.MarkRebasePending(
            "feat/1-test",
            ExpectedPrUrl,
            DateTimeOffset.UtcNow.AddDays(1),
            DateTimeOffset.UtcNow)
            .MarkChecksPending(new RebaseOutcome.UpToDate(), DateTimeOffset.UtcNow);
        await _dbContext.TransitionAsync(inProgress, checksPending, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        IssueSummary? result = await _sut.GetIssueSummaryAsync(checksPending.Id, TestContext.Current.CancellationToken);

        // Assert
        IssueSummary summary = result.ShouldNotBeNull();
        summary.State.ShouldBe("checks_pending");
        summary.PullRequestUrl.ShouldBe(ExpectedPrUrl);
    }

    [Fact]
    public async Task WhenReviewAfterSkippedMerge_SummaryCarriesMergeOutcomeAndReason()
    {
        // Arrange
        ReviewIssue review = new IssueBuilder()
            .MergePending()
            .ToReviewMarkedReady(new MergeOutcome.Skipped("head_moved"), DateTimeOffset.UtcNow);
        _dbContext.Set<Issue>().Add(review);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        IssueSummary? result = await _sut.GetIssueSummaryAsync(review.Id, TestContext.Current.CancellationToken);

        // Assert
        IssueSummary summary = result.ShouldNotBeNull();
        summary.ShouldSatisfyAllConditions(
            () => summary.State.ShouldBe("review"),
            () => summary.MergeOutcome.ShouldBe("skipped"),
            () => summary.MergeSkippedReason.ShouldBe("head_moved"));
    }

    [Fact]
    public async Task WhenReviewAfterSkippedReview_SummaryCarriesReviewOutcomeAndReason()
    {
        // Arrange
        ReviewIssue review = new IssueBuilder().ReviewSkipped();
        _dbContext.Set<Issue>().Add(review);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        IssueSummary? result = await _sut.GetIssueSummaryAsync(review.Id, TestContext.Current.CancellationToken);

        // Assert
        IssueSummary summary = result.ShouldNotBeNull();
        summary.ShouldSatisfyAllConditions(
            () => summary.State.ShouldBe("review"),
            () => summary.ReviewOutcome.ShouldBe("skipped"),
            () => summary.ReviewSkippedReason.ShouldBe("verdict_invalid"));
    }

    [Fact]
    public async Task WhenReviewNeverWentThroughTheReviewStep_ReviewOutcomeIsNullOnSummary()
    {
        // Arrange
        ReviewIssue review = new IssueBuilder().Review();
        _dbContext.Set<Issue>().Add(review);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        IssueSummary? result = await _sut.GetIssueSummaryAsync(review.Id, TestContext.Current.CancellationToken);

        // Assert
        IssueSummary summary = result.ShouldNotBeNull();
        summary.ShouldSatisfyAllConditions(
            () => summary.ReviewOutcome.ShouldBeNull(),
            () => summary.ReviewSkippedReason.ShouldBeNull());
    }

    [Fact]
    public async Task WhenReviewNeverMergePending_MergeOutcomeIsNullOnSummary()
    {
        // Arrange
        ReviewIssue review = new IssueBuilder().Review();
        _dbContext.Set<Issue>().Add(review);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        IssueSummary? result = await _sut.GetIssueSummaryAsync(review.Id, TestContext.Current.CancellationToken);

        // Assert
        IssueSummary summary = result.ShouldNotBeNull();
        summary.MergeOutcome.ShouldBeNull();
        summary.MergeSkippedReason.ShouldBeNull();
    }

    [Fact]
    public async Task WhenNonReviewIssue_ChecksOutcomeIsNullOnSummary()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        DetectedIssue detected = await CreateAndPersistDetectedIssueAsync(repositoryId);

        // Act
        IssueSummary? result = await _sut.GetIssueSummaryAsync(detected.Id, TestContext.Current.CancellationToken);

        // Assert
        IssueSummary summary = result.ShouldNotBeNull();
        summary.State.ShouldBe("detected");
        summary.ChecksOutcome.ShouldBeNull();
    }

    [Theory]
    [InlineData("review")]
    [InlineData("checks_pending")]
    [InlineData("rebase_pending")]
    [InlineData("revision_queued")]
    [InlineData("revision_in_progress")]
    [InlineData("revision_failed")]
    [InlineData("continuable_failed")]
    [InlineData("completed")]
    public async Task WhenStateStoresPullRequestUrl_PullRequestUrlIsPopulatedOnSummary(string state)
    {
        // Arrange
        const string ExpectedPrUrl = "https://github.com/owner/repo/pull/9";
        IssueBuilder builder = new IssueBuilder().WithPullRequestUrl(ExpectedPrUrl);
        Issue issue = BuildState(builder, state);
        _dbContext.Set<Issue>().Add(issue);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        IssueSummary? result = await _sut.GetIssueSummaryAsync(issue.Id, TestContext.Current.CancellationToken);

        // Assert
        IssueSummary summary = result.ShouldNotBeNull();
        summary.State.ShouldBe(state);
        summary.PullRequestUrl.ShouldBe(ExpectedPrUrl);
    }

    [Fact]
    public async Task WhenContinuableFailedStoresEmptyPullRequestUrl_PullRequestUrlIsNullOnSummary()
    {
        // Arrange — failing from in_progress before a PR opened stores string.Empty
        ContinuableFailedIssue issue = new IssueBuilder().ContinuableFailed();
        _dbContext.Set<Issue>().Add(issue);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        IssueSummary? result = await _sut.GetIssueSummaryAsync(issue.Id, TestContext.Current.CancellationToken);

        // Assert
        IssueSummary summary = result.ShouldNotBeNull();
        summary.State.ShouldBe("continuable_failed");
        summary.PullRequestUrl.ShouldBeNull();
    }

    [Fact]
    public async Task WhenCompletedStoresEmptyPullRequestUrl_PullRequestUrlIsNullOnSummary()
    {
        // Arrange
        CompletedIssue issue = new IssueBuilder().WithPullRequestUrl(string.Empty).Completed();
        _dbContext.Set<Issue>().Add(issue);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        IssueSummary? result = await _sut.GetIssueSummaryAsync(issue.Id, TestContext.Current.CancellationToken);

        // Assert
        IssueSummary summary = result.ShouldNotBeNull();
        summary.State.ShouldBe("completed");
        summary.PullRequestUrl.ShouldBeNull();
    }

    [Fact]
    public async Task WhenIssueWasNeverRevised_RoundIsOne()
    {
        // Arrange
        DetectedIssue issue = await CreateAndPersistDetectedIssueAsync(MonitoredRepositoryId.New());
        _dbContext.ChangeTracker.Clear();

        // Act
        IssueSummary? result = await _sut.GetIssueSummaryAsync(issue.Id, TestContext.Current.CancellationToken);

        // Assert
        result.ShouldNotBeNull().Round.ShouldBe(1);
    }

    [Fact]
    public async Task WhenIssueWasRevised_RoundCountsTheRevision()
    {
        // Arrange
        RevisionQueuedIssue issue = new IssueBuilder().RevisionQueued();
        _dbContext.Set<Issue>().Add(issue);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        IssueSummary? result = await _sut.GetIssueSummaryAsync(issue.Id, TestContext.Current.CancellationToken);

        // Assert
        result.ShouldNotBeNull().Round.ShouldBe(2);
    }

    [Theory]
    [InlineData("review_feedback", "revision_queued")]
    [InlineData("review_feedback", "revision_in_progress")]
    [InlineData("review_feedback", "revision_failed")]
    [InlineData("failed_checks", "revision_queued")]
    [InlineData("failed_checks", "revision_in_progress")]
    [InlineData("failed_checks", "revision_failed")]
    [InlineData("rebase_conflict", "revision_queued")]
    [InlineData("rebase_conflict", "revision_in_progress")]
    [InlineData("rebase_conflict", "revision_failed")]
    [InlineData("input_provided", "revision_queued")]
    [InlineData("input_provided", "revision_in_progress")]
    [InlineData("input_provided", "revision_failed")]
    public async Task WhenRevisionState_RevisionTriggerKindIsTheTriggerDiscriminator(string triggerKind, string state)
    {
        // Arrange
        Issue issue = BuildRevisionState(new IssueBuilder(), triggerKind, state);
        _dbContext.Set<Issue>().Add(issue);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        IssueSummary? result = await _sut.GetIssueSummaryAsync(issue.Id, TestContext.Current.CancellationToken);

        // Assert
        IssueSummary summary = result.ShouldNotBeNull();
        summary.State.ShouldBe(state);
        summary.RevisionTriggerKind.ShouldBe(triggerKind);
    }

    [Theory]
    [InlineData("review")]
    [InlineData("checks_pending")]
    [InlineData("rebase_pending")]
    [InlineData("continuable_failed")]
    [InlineData("completed")]
    public async Task WhenNonRevisionState_RevisionTriggerKindIsNull(string state)
    {
        // Arrange
        Issue issue = BuildState(new IssueBuilder(), state);
        _dbContext.Set<Issue>().Add(issue);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        IssueSummary? result = await _sut.GetIssueSummaryAsync(issue.Id, TestContext.Current.CancellationToken);

        // Assert
        IssueSummary summary = result.ShouldNotBeNull();
        summary.State.ShouldBe(state);
        summary.RevisionTriggerKind.ShouldBeNull();
    }

    [Fact]
    public async Task WhenAwaitingInput_RevisionTriggerKindIsNull()
    {
        // Arrange
        AwaitingInputIssue issue = new IssueBuilder().AwaitingInput();
        _dbContext.Set<Issue>().Add(issue);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        IssueSummary? result = await _sut.GetIssueSummaryAsync(issue.Id, TestContext.Current.CancellationToken);

        // Assert
        IssueSummary summary = result.ShouldNotBeNull();
        summary.State.ShouldBe("awaiting_input");
        summary.RevisionTriggerKind.ShouldBeNull();
    }

    [Theory]
    [InlineData("review_feedback", "review_fix")]
    [InlineData("failed_checks", "checks_fix")]
    [InlineData("rebase_conflict", "conflict_fix")]
    [InlineData("input_provided", "input_resume")]
    [InlineData("review_findings", "findings_fix")]
    public async Task WhenRevisionQueued_RunKindNamesTheTrigger(string triggerKind, string expectedRunKind)
    {
        // Arrange
        Issue issue = BuildRevisionState(new IssueBuilder(), triggerKind, "revision_queued");
        _dbContext.Set<Issue>().Add(issue);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        IssueSummary? result = await _sut.GetIssueSummaryAsync(issue.Id, TestContext.Current.CancellationToken);

        // Assert
        result.ShouldNotBeNull().RunKind.ShouldBe(expectedRunKind);
    }

    [Theory]
    [InlineData("detected", "triage")]
    [InlineData("triage_queued", "triage")]
    [InlineData("queued", "fresh")]
    [InlineData("continuation_queued", "continuation")]
    [InlineData("in_progress", "fresh")]
    [InlineData("review", null)]
    public async Task WhenInState_SummaryCarriesTheRunKind(string state, string? expectedRunKind)
    {
        // Arrange
        Issue issue = state switch
        {
            "detected" => new IssueBuilder().Detected(),
            "triage_queued" => new IssueBuilder().TriageQueued(),
            "queued" => new IssueBuilder().FreshQueued(),
            "continuation_queued" => new IssueBuilder().ContinuableFailed().Retry(DateTimeOffset.UtcNow),
            "in_progress" => new IssueBuilder().InProgress(),
            _ => BuildState(new IssueBuilder(), state),
        };
        _dbContext.Set<Issue>().Add(issue);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        IssueSummary? result = await _sut.GetIssueSummaryAsync(issue.Id, TestContext.Current.CancellationToken);

        // Assert
        IssueSummary summary = result.ShouldNotBeNull();
        summary.State.ShouldBe(state);
        summary.RunKind.ShouldBe(expectedRunKind);
    }

    private static Issue BuildRevisionState(IssueBuilder builder, string triggerKind, string state)
    {
        RevisionQueuedIssue queued = triggerKind switch
        {
            "review_feedback" => builder.RevisionQueued(),
            "failed_checks" => builder.ChecksPending().FixChecks([new FailingCheck("ci/build", "failure", null)],
            DateTimeOffset.UtcNow),
            "rebase_conflict" => builder.RebasePending().ResolveConflict(DateTimeOffset.UtcNow),
            "review_findings" => builder.RevisionQueuedFromReviewFindings(),
            "input_provided" => (RevisionQueuedIssue)builder
                .AwaitingInputPosted(DateTimeOffset.UtcNow.AddMinutes(-5))
                .ProvideInput(ClarificationInput.FromComments("Use SQLite."), DateTimeOffset.UtcNow, DateTimeOffset.UtcNow),
            _ => throw new ArgumentOutOfRangeException(nameof(triggerKind), triggerKind, null),
        };

        return state switch
        {
            "revision_queued" => queued,
            "revision_in_progress" => queued.Claim(WorkerRunId.New(),
            DateTimeOffset.UtcNow),
            "revision_failed" => queued.Claim(WorkerRunId.New(),
            DateTimeOffset.UtcNow)
                .MarkFailed("Container exited with code 1", FailureCategory.NonZeroExit, DateTimeOffset.UtcNow),
            _ => throw new ArgumentOutOfRangeException(nameof(state), state, null),
        };
    }

    private static Issue BuildState(IssueBuilder builder, string state) =>
        state switch
        {
            "review" => builder.Review(),
            "checks_pending" => builder.ChecksPending(),
            "rebase_pending" => builder.RebasePending(),
            "merge_pending" => builder.MergePending(),
            "revision_queued" => builder.RevisionQueued(),
            "revision_in_progress" => builder.RevisionInProgress(),
            "revision_failed" => builder.RevisionFailed(),
            "continuable_failed" => builder.ContinuableFailedFromReview(),
            "completed" => builder.Completed(),
            _ => throw new ArgumentOutOfRangeException(nameof(state), state, null),
        };

    [Fact]
    public async Task WhenMergePendingAndWaitingToCatchUp_MergeStepIsWaiting()
    {
        // Arrange
        MergePendingIssue issue = new IssueBuilder().MergePending();
        _dbContext.Set<Issue>().Add(issue);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();
        _mergeQueue.Waiting.Add((issue.MonitoredRepositoryId, issue.IssueNumber));

        // Act
        IssueSummary? result = await _sut.GetIssueSummaryAsync(issue.Id, TestContext.Current.CancellationToken);

        // Assert
        result.ShouldNotBeNull().Lifecycle.ShouldNotBeNull().Single(l => l.Status == LifecycleStepInfo.CurrentStatus)
            .ShouldBe(new LifecycleStepInfo("merge", "code", "current", "waiting"));
    }

    [Fact]
    public async Task WhenMergePendingAndNotWaiting_MergeStepIsRunning()
    {
        // Arrange
        MergePendingIssue issue = new IssueBuilder().MergePending();
        _dbContext.Set<Issue>().Add(issue);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        IssueSummary? result = await _sut.GetIssueSummaryAsync(issue.Id, TestContext.Current.CancellationToken);

        // Assert
        result.ShouldNotBeNull().Lifecycle.ShouldNotBeNull().Single(l => l.Status == LifecycleStepInfo.CurrentStatus)
            .ShouldBe(new LifecycleStepInfo("merge", "code", "current", "running"));
        _mergeQueue.WaitingReads.ShouldHaveSingleItem().ShouldBe([issue.MonitoredRepositoryId]);
    }

    [Fact]
    public async Task WhenNotMergePending_ReadsNoWaitingEntries()
    {
        // Arrange
        ReviewIssue review = new IssueBuilder().Review();
        _dbContext.Set<Issue>().Add(review);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        await _sut.GetIssueSummaryAsync(review.Id, TestContext.Current.CancellationToken);

        // Assert
        _mergeQueue.WaitingReads.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenAwaitingInputPostIsPending_SummaryCarriesPendingPostStatusAndNoCommentUrl()
    {
        // Arrange
        AwaitingInputIssue issue = new IssueBuilder().AwaitingInput();
        _dbContext.Set<Issue>().Add(issue);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        IssueSummary? result = await _sut.GetIssueSummaryAsync(issue.Id, TestContext.Current.CancellationToken);

        // Assert
        IssueSummary summary = result.ShouldNotBeNull();
        summary.ShouldSatisfyAllConditions(
            () => summary.QuestionPostStatus.ShouldBe("pending"),
            () => summary.QuestionCommentUrl.ShouldBeNull());
    }

    [Fact]
    public async Task WhenAwaitingInputPostIsPosted_SummaryCarriesPostedStatusAndTheCommentUrl()
    {
        // Arrange
        AwaitingInputIssue issue = new IssueBuilder().AwaitingInput();
        issue.RecordQuestionPosted(
            commentId: 42,
            DateTimeOffset.UtcNow,
            commentUrl: "https://github.com/acme/repo/issues/7#issuecomment-42");
        _dbContext.Set<Issue>().Add(issue);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        IssueSummary? result = await _sut.GetIssueSummaryAsync(issue.Id, TestContext.Current.CancellationToken);

        // Assert
        IssueSummary summary = result.ShouldNotBeNull();
        summary.ShouldSatisfyAllConditions(
            () => summary.QuestionPostStatus.ShouldBe("posted"),
            () => summary.QuestionCommentUrl.ShouldBe("https://github.com/acme/repo/issues/7#issuecomment-42"));
    }

    [Fact]
    public async Task WhenAwaitingInputPostIsPostedWithoutUrl_SummaryCarriesPostedStatusAndNoCommentUrl()
    {
        // Arrange
        AwaitingInputIssue issue = new IssueBuilder().AwaitingInputPosted(DateTimeOffset.UtcNow);
        _dbContext.Set<Issue>().Add(issue);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        IssueSummary? result = await _sut.GetIssueSummaryAsync(issue.Id, TestContext.Current.CancellationToken);

        // Assert
        IssueSummary summary = result.ShouldNotBeNull();
        summary.ShouldSatisfyAllConditions(
            () => summary.QuestionPostStatus.ShouldBe("posted"),
            () => summary.QuestionCommentUrl.ShouldBeNull());
    }

    [Fact]
    public async Task WhenAwaitingInputPostFailed_SummaryCarriesFailedPostStatusAndNoCommentUrl()
    {
        // Arrange
        AwaitingInputIssue issue = new IssueBuilder().AwaitingInput();
        issue.RecordQuestionPostFailed("forbidden", transient: false, DateTimeOffset.UtcNow);
        _dbContext.Set<Issue>().Add(issue);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        IssueSummary? result = await _sut.GetIssueSummaryAsync(issue.Id, TestContext.Current.CancellationToken);

        // Assert
        IssueSummary summary = result.ShouldNotBeNull();
        summary.ShouldSatisfyAllConditions(
            () => summary.QuestionPostStatus.ShouldBe("failed"),
            () => summary.QuestionCommentUrl.ShouldBeNull());
    }

    [Fact]
    public async Task WhenNotAwaitingInput_SummaryCarriesNoQuestionPostFields()
    {
        // Arrange
        DetectedIssue detected = await CreateAndPersistDetectedIssueAsync(MonitoredRepositoryId.New());

        // Act
        IssueSummary? result = await _sut.GetIssueSummaryAsync(detected.Id, TestContext.Current.CancellationToken);

        // Assert
        IssueSummary summary = result.ShouldNotBeNull();
        summary.ShouldSatisfyAllConditions(
            () => summary.QuestionPostStatus.ShouldBeNull(),
            () => summary.QuestionCommentUrl.ShouldBeNull());
    }
}
