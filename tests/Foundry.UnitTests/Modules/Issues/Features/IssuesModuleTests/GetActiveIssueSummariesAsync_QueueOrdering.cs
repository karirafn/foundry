using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Features;
using Foundry.Modules.Issues.Features.Claiming;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Modules.Settings.Contracts.Queries;
using Foundry.Modules.Workers.Contracts;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Features.IssuesModuleTests;

/// <summary>
/// Tests for the queued-issue Dispatch Order partition in GetActiveIssueSummariesAsync.
/// Eligible-repo queued issues (in Dispatch Order) come before ineligible-repo queued issues
/// (also in Dispatch Order, using each repository's real position from display info, falling back
/// to a sentinel position). Non-queued active states follow separately.
/// </summary>
public sealed class GetActiveIssueSummariesAsync_QueueOrdering : IAsyncDisposable
{
    // Every seeded issue starts at the same moment, so the order falls to TierRank, Position and IssueNumber.
    private static readonly DateTimeOffset StartedTogether = new(2026, 6, 1, 8, 0, 0, TimeSpan.Zero);

    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;
    private readonly StubPendingPostmortemQueries _pendingPostmortems = new();

    private static readonly DateTimeOffset Now = new(2026, 6, 26, 12, 0, 0, TimeSpan.Zero);

    public GetActiveIssueSummariesAsync_QueueOrdering()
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

    private IIssueQueries BuildSut(IRepositoryEligibilityQuery eligibilityQuery) =>
        BuildSut(eligibilityQuery, new NullGlobalSettingsQueries());

    private IIssueQueries BuildSut(IRepositoryEligibilityQuery eligibilityQuery, IGlobalSettingsQueries globalSettingsQueries) =>
        BuildSut(eligibilityQuery, globalSettingsQueries, new NullRepositorySlugQueries());

    private IIssueQueries BuildSut(IRepositoryEligibilityQuery eligibilityQuery, IRepositorySlugQueries slugQueries) =>
        BuildSut(eligibilityQuery, new NullGlobalSettingsQueries(), slugQueries);

    private IIssueQueries BuildSut(
        IRepositoryEligibilityQuery eligibilityQuery,
        IGlobalSettingsQueries globalSettingsQueries,
        IRepositorySlugQueries slugQueries) =>
        new IssueQueries(
            _dbContext,
            slugQueries,
            eligibilityQuery,
            new NullWorkerRunQueries(),
            new InFlightWorkerCountQuery(_dbContext, new NullWorkerRunQueries()),
            globalSettingsQueries,
            new NullMergeQueueQueries(),
            new NullReviewConflictQueries(),
            new NullRepositoryLifecycleSettingsQueries(),
            new StubPostmortemStatusQueries(),
            _pendingPostmortems,
            new StubRevertedFileRestoreQueries(),
            new NullChecksRunQueries(),
            new NullChecksRunQueries(),
            TimeProvider.System);

    private FreshQueuedIssue SeedQueuedIssue(
        MonitoredRepositoryId repositoryId,
        int issueNumber,
        DateTimeOffset? detectedAt = null)
    {
        FreshQueuedIssue queued = new IssueBuilder()
            .WithTransitionedAt(StartedTogether)
            .WithMonitoredRepositoryId(repositoryId)
            .WithIssueNumber(issueNumber)
            .WithTitle($"Issue {issueNumber}")
            .WithDetectedAt(detectedAt ?? Now)
            .FreshQueued();
        _dbContext.Set<Issue>().Add(queued);
        _dbContext.SaveChanges();
        _dbContext.ChangeTracker.Clear();
        return queued;
    }

    private RevisionQueuedIssue SeedRevisionQueuedIssue(
        MonitoredRepositoryId repositoryId,
        int issueNumber,
        DateTimeOffset? detectedAt = null)
    {
        RevisionQueuedIssue revisionQueued = new IssueBuilder()
            .WithTransitionedAt(StartedTogether)
            .WithMonitoredRepositoryId(repositoryId)
            .WithIssueNumber(issueNumber)
            .WithTitle($"Issue {issueNumber}")
            .WithDetectedAt(detectedAt ?? Now)
            .WithBranchName($"feat/issue-{issueNumber}")
            .WithPullRequestUrl($"https://github.com/owner/repo/pull/{issueNumber}")
            .WithFeedbackCutoffAt(Now)
            .WithReviewComments([new ReviewComment("Please revise.")])
            .RevisionQueued();
        _dbContext.Set<Issue>().Add(revisionQueued);
        _dbContext.SaveChanges();
        _dbContext.ChangeTracker.Clear();
        return revisionQueued;
    }

    private ContinuationQueuedIssue SeedContinuationQueuedIssue(
        MonitoredRepositoryId repositoryId,
        int issueNumber,
        DateTimeOffset? detectedAt = null)
    {
        ContinuableFailedIssue continuableFailed = new IssueBuilder()
            .WithTransitionedAt(StartedTogether)
            .WithMonitoredRepositoryId(repositoryId)
            .WithIssueNumber(issueNumber)
            .WithTitle($"Issue {issueNumber}")
            .WithDetectedAt(detectedAt ?? Now)
            .WithBranchName($"feat/issue-{issueNumber}")
            .WithFailureReason("Non-zero exit code: 1")
            .WithFailureCategory(FailureCategory.NonZeroExit)
            .WithFailedAt(Now)
            .ContinuableFailed();
        ContinuationQueuedIssue continuationQueued = continuableFailed.Retry(DateTimeOffset.UtcNow);
        _dbContext.Set<Issue>().Add(continuationQueued);
        _dbContext.SaveChanges();
        _dbContext.ChangeTracker.Clear();
        return continuationQueued;
    }

    private DetectedIssue SeedDetectedIssue(
        MonitoredRepositoryId repositoryId,
        int issueNumber,
        DateTimeOffset? detectedAt = null)
    {
        DetectedIssue detected = new IssueBuilder()
            .WithTransitionedAt(StartedTogether)
            .WithMonitoredRepositoryId(repositoryId)
            .WithIssueNumber(issueNumber)
            .WithTitle($"Issue {issueNumber}")
            .WithDetectedAt(detectedAt ?? Now)
            .Detected();
        _dbContext.Set<Issue>().Add(detected);
        _dbContext.SaveChanges();
        _dbContext.ChangeTracker.Clear();
        return detected;
    }

    [Fact]
    public async Task WhenQueuedIssuesAcrossTiers_OrderedByDispatchKey_TierRankFirst()
    {
        // Arrange: RevisionQueued (rank 0) should come before ContinuationQueued (rank 2)
        // and FreshQueuedIssue (rank 4), even if detected later.
        MonitoredRepositoryId repoA = MonitoredRepositoryId.New();

        SeedQueuedIssue(repoA, issueNumber: 1, detectedAt: Now.AddHours(-3));
        SeedContinuationQueuedIssue(repoA, issueNumber: 2, detectedAt: Now.AddHours(-2));
        SeedRevisionQueuedIssue(repoA, issueNumber: 3, detectedAt: Now.AddHours(-1));

        StubEligibilityQuery eligibilityQuery = new(
            [new EligibleRepository(repoA.Value, Position: 1, MaxConcurrentWorkers: 1, Host: "github.com")],
            new Dictionary<Guid, string>());

        IIssueQueries sut = BuildSut(eligibilityQuery);

        // Act
        IReadOnlyList<IssueSummary> result = await sut.GetActiveIssueSummariesAsync(
            repositoryId: null,
            states: null,
            TestContext.Current.CancellationToken);

        // Assert — Dispatch Order: revision_queued (rank 0), continuation_queued (rank 1), queued (rank 2)
        result.Count.ShouldBe(3);
        result[0].State.ShouldBe("revision_queued");
        result[1].State.ShouldBe("continuation_queued");
        result[2].State.ShouldBe("queued");
    }

    [Fact]
    public async Task WhenAStartedIssueAndAnUnstartedTriageAreQueued_TheStartedIssueComesFirst()
    {
        // Arrange — the triage ranks before fresh work by tier, but it has not started
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        _dbContext.Set<Issue>().Add(new IssueBuilder().WithMonitoredRepositoryId(repositoryId).WithIssueNumber(1).TriageQueued());
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        SeedQueuedIssue(repositoryId, issueNumber: 9);

        IIssueQueries sut = BuildSut(new StubEligibilityQuery(
            [new EligibleRepository(repositoryId.Value, Position: 0, MaxConcurrentWorkers: 5, Host: "github.com")],
            new Dictionary<Guid, string>()));

        // Act
        IReadOnlyList<IssueSummary> result = await sut.GetActiveIssueSummariesAsync(
            repositoryId: null,
            states: null,
            TestContext.Current.CancellationToken);

        // Assert
        result.Select(r => r.IssueNumber).ShouldBe([9, 1]);
    }

    [Fact]
    public async Task WhenAnEarlierStartedPostmortemWaits_ItTakesItsRepositorysSlotAheadOfTheQueuedIssue()
    {
        // Arrange — repository A (position 0, one worker) has a waiting post-mortem started before its queued issue,
        // so its only slot goes to the post-mortem and repository B's issue is placed first.
        MonitoredRepositoryId repositoryA = MonitoredRepositoryId.New();
        MonitoredRepositoryId repositoryB = MonitoredRepositoryId.New();
        CompletedIssue finished = new IssueBuilder()
            .WithMonitoredRepositoryId(repositoryA)
            .WithIssueNumber(30)
            .WithTransitionedAt(StartedTogether.AddHours(-1))
            .Completed();
        _dbContext.Set<Issue>().Add(finished);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _pendingPostmortems.Wait(finished.Id.Value, Now);
        SeedQueuedIssue(repositoryA, issueNumber: 1);
        SeedQueuedIssue(repositoryB, issueNumber: 2);

        IIssueQueries sut = BuildSut(new StubEligibilityQuery(
            [
                new EligibleRepository(repositoryA.Value, Position: 0, MaxConcurrentWorkers: 1, Host: "github.com"),
                new EligibleRepository(repositoryB.Value, Position: 1, MaxConcurrentWorkers: 1, Host: "github.com"),
            ],
            new Dictionary<Guid, string>()));

        // Act
        IReadOnlyList<IssueSummary> result = await sut.GetActiveIssueSummariesAsync(
            repositoryId: null,
            states: ["queued"],
            TestContext.Current.CancellationToken);

        // Assert — the post-mortem is not a queued row
        result.Select(r => r.IssueNumber).ShouldBe([2, 1]);
    }

    [Fact]
    public async Task WhenQueuedIssuesSameTierDifferentRepoPositions_OrderedByPosition()
    {
        // Arrange: two QueuedIssues on repos with different positions — lower position first.
        MonitoredRepositoryId repoAtPosition2 = MonitoredRepositoryId.New();
        MonitoredRepositoryId repoAtPosition1 = MonitoredRepositoryId.New();

        // Both detected at the same time so tie-break is only position.
        SeedQueuedIssue(repoAtPosition2, issueNumber: 10, detectedAt: Now);
        SeedQueuedIssue(repoAtPosition1, issueNumber: 20, detectedAt: Now);

        StubEligibilityQuery eligibilityQuery = new(
            [
                new EligibleRepository(repoAtPosition2.Value, Position: 2, MaxConcurrentWorkers: 1, Host: "github.com"),
                new EligibleRepository(repoAtPosition1.Value, Position: 1, MaxConcurrentWorkers: 1, Host: "github.com"),
            ],
            new Dictionary<Guid, string>());

        IIssueQueries sut = BuildSut(eligibilityQuery);

        // Act
        IReadOnlyList<IssueSummary> result = await sut.GetActiveIssueSummariesAsync(
            repositoryId: null,
            states: null,
            TestContext.Current.CancellationToken);

        // Assert — repo with position 1 comes before repo with position 2.
        result.Count.ShouldBe(2);
        result[0].IssueNumber.ShouldBe(20);
        result[1].IssueNumber.ShouldBe(10);
    }

    [Fact]
    public async Task WhenQueuedIssuesSameTierAndPosition_OrderedByIssueNumberAscending()
    {
        // Arrange: two QueuedIssues in same repo (same position); #12 is detected after #50
        // but the lower issue number is dispatched first (ADR 0025).
        MonitoredRepositoryId repo = MonitoredRepositoryId.New();
        DateTimeOffset older = Now.AddHours(-2);
        DateTimeOffset newer = Now.AddHours(-1);

        SeedQueuedIssue(repo, issueNumber: 50, detectedAt: older);
        SeedQueuedIssue(repo, issueNumber: 12, detectedAt: newer);

        StubEligibilityQuery eligibilityQuery = new(
            [new EligibleRepository(repo.Value, Position: 1, MaxConcurrentWorkers: 1, Host: "github.com")],
            new Dictionary<Guid, string>());

        IIssueQueries sut = BuildSut(eligibilityQuery);

        // Act
        IReadOnlyList<IssueSummary> result = await sut.GetActiveIssueSummariesAsync(
            repositoryId: null,
            states: null,
            TestContext.Current.CancellationToken);

        // Assert — lower issue number dispatched first, regardless of detection order.
        result.Count.ShouldBe(2);
        result[0].IssueNumber.ShouldBe(12);
        result[1].IssueNumber.ShouldBe(50);
    }

    [Fact]
    public async Task WhenEligibleAndIneligibleQueuedIssues_EligibleComeFirst()
    {
        // Arrange: one queued on an eligible repo, one queued on an ineligible repo.
        MonitoredRepositoryId eligibleRepo = MonitoredRepositoryId.New();
        MonitoredRepositoryId ineligibleRepo = MonitoredRepositoryId.New();

        // Ineligible issue detected earlier — but eligible should still come first.
        SeedQueuedIssue(ineligibleRepo, issueNumber: 1, detectedAt: Now.AddHours(-10));
        SeedQueuedIssue(eligibleRepo, issueNumber: 2, detectedAt: Now.AddHours(-1));

        StubEligibilityQuery eligibilityQuery = new(
            [new EligibleRepository(eligibleRepo.Value, Position: 1, MaxConcurrentWorkers: 1, Host: "github.com")],
            new Dictionary<Guid, string>
            {
                [ineligibleRepo.Value] = "ineligible",
            });

        IIssueQueries sut = BuildSut(eligibilityQuery);

        // Act
        IReadOnlyList<IssueSummary> result = await sut.GetActiveIssueSummariesAsync(
            repositoryId: null,
            states: null,
            TestContext.Current.CancellationToken);

        // Assert — eligible queued (issue 2) precedes ineligible queued (issue 1).
        result.Count.ShouldBe(2);
        result[0].IssueNumber.ShouldBe(2);
        result[1].IssueNumber.ShouldBe(1);
    }

    [Fact]
    public async Task WhenIneligibleQueuedIssuesWithoutDisplayInfo_FallBackToSentinelAndSortByIssueNumber()
    {
        // Arrange: two ineligible-repo queued issues with no display info — sentinel position,
        // sort by issue number then Id.
        MonitoredRepositoryId ineligibleRepo = MonitoredRepositoryId.New();
        DateTimeOffset older = Now.AddHours(-3);
        DateTimeOffset newer = Now.AddHours(-1);

        SeedQueuedIssue(ineligibleRepo, issueNumber: 2, detectedAt: older);
        SeedQueuedIssue(ineligibleRepo, issueNumber: 1, detectedAt: newer);

        StubEligibilityQuery eligibilityQuery = new(
            [],
            new Dictionary<Guid, string>
            {
                [ineligibleRepo.Value] = "ineligible",
            });

        IIssueQueries sut = BuildSut(eligibilityQuery);

        // Act
        IReadOnlyList<IssueSummary> result = await sut.GetActiveIssueSummariesAsync(
            repositoryId: null,
            states: null,
            TestContext.Current.CancellationToken);

        // Assert — lower issue number first among ineligibles, regardless of detection order.
        result.Count.ShouldBe(2);
        result[0].IssueNumber.ShouldBe(1);
        result[1].IssueNumber.ShouldBe(2);
    }

    [Fact]
    public async Task WhenIneligibleQueuedIssuesInTwoRepos_GroupedByRealPositionThenIssueNumber_AfterEligible()
    {
        // Arrange: two ineligible repos with real positions 3 and 1, plus one eligible repo.
        // Issues are seeded so that sentinel ordering by Id would interleave them.
        MonitoredRepositoryId eligibleRepo = MonitoredRepositoryId.New();
        MonitoredRepositoryId ineligibleLater = MonitoredRepositoryId.New();   // position 3
        MonitoredRepositoryId ineligibleEarlier = MonitoredRepositoryId.New(); // position 1

        SeedQueuedIssue(ineligibleLater, issueNumber: 1);
        SeedQueuedIssue(ineligibleEarlier, issueNumber: 7);
        SeedQueuedIssue(ineligibleLater, issueNumber: 4);
        SeedQueuedIssue(ineligibleEarlier, issueNumber: 2);
        SeedQueuedIssue(eligibleRepo, issueNumber: 99);

        StubRepositorySlugQueries slugQueries = new();
        slugQueries.AddSlug(eligibleRepo, "owner/eligible", position: 2);
        slugQueries.AddSlug(ineligibleLater, "owner/later", position: 3);
        slugQueries.AddSlug(ineligibleEarlier, "owner/earlier", position: 1);

        StubEligibilityQuery eligibilityQuery = new(
            [new EligibleRepository(eligibleRepo.Value, Position: 2, MaxConcurrentWorkers: 1, Host: "github.com")],
            new Dictionary<Guid, string>
            {
                [ineligibleLater.Value] = "ineligible",
                [ineligibleEarlier.Value] = "ineligible",
            });

        IIssueQueries sut = BuildSut(eligibilityQuery, slugQueries);

        // Act
        IReadOnlyList<IssueSummary> result = await sut.GetActiveIssueSummariesAsync(
            repositoryId: null,
            states: null,
            TestContext.Current.CancellationToken);

        // Assert — eligible first, then ineligible grouped by real position, then issue number.
        result.Select(s => s.IssueNumber).ShouldBe([99, 2, 7, 1, 4]);
    }

    [Fact]
    public async Task WhenIneligibleQueuedIssueHasNoDisplayInfo_SortsAfterIneligibleWithRealPosition()
    {
        // Arrange: one ineligible repo has display info, the other does not (int.MaxValue fallback).
        MonitoredRepositoryId withInfo = MonitoredRepositoryId.New();
        MonitoredRepositoryId withoutInfo = MonitoredRepositoryId.New();

        SeedQueuedIssue(withoutInfo, issueNumber: 1);
        SeedQueuedIssue(withInfo, issueNumber: 5);

        StubRepositorySlugQueries slugQueries = new();
        slugQueries.AddSlug(withInfo, "owner/with-info", position: 4);

        StubEligibilityQuery eligibilityQuery = new(
            [],
            new Dictionary<Guid, string>
            {
                [withInfo.Value] = "ineligible",
                [withoutInfo.Value] = "ineligible",
            });

        IIssueQueries sut = BuildSut(eligibilityQuery, slugQueries);

        // Act
        IReadOnlyList<IssueSummary> result = await sut.GetActiveIssueSummariesAsync(
            repositoryId: null,
            states: null,
            TestContext.Current.CancellationToken);

        // Assert
        result.Select(s => s.IssueNumber).ShouldBe([5, 1]);
    }

    [Fact]
    public async Task WhenIneligibleQueuedIssue_RetainsRepositoryEligibilityStatus()
    {
        // Arrange
        MonitoredRepositoryId ineligibleRepo = MonitoredRepositoryId.New();
        SeedQueuedIssue(ineligibleRepo, issueNumber: 1);

        StubEligibilityQuery eligibilityQuery = new(
            [],
            new Dictionary<Guid, string>
            {
                [ineligibleRepo.Value] = "missing_credentials",
            });

        IIssueQueries sut = BuildSut(eligibilityQuery);

        // Act
        IReadOnlyList<IssueSummary> result = await sut.GetActiveIssueSummariesAsync(
            repositoryId: null,
            states: null,
            TestContext.Current.CancellationToken);

        // Assert
        result.ShouldHaveSingleItem();
        result[0].RepositoryEligibilityStatus.ShouldBe("missing_credentials");
    }

    [Fact]
    public async Task WhenNonQueuedAndQueuedActiveIssues_QueuedComeFirstNonQueuedNotInterleaved()
    {
        // Arrange: a detected (non-queued) and a queued issue on the same repo.
        // The queued issue must precede the non-queued, regardless of DetectedAt.
        MonitoredRepositoryId repo = MonitoredRepositoryId.New();

        // Detected issue is older (would come first under pure DetectedAt DESC).
        SeedDetectedIssue(repo, issueNumber: 1, detectedAt: Now.AddHours(-10));
        SeedQueuedIssue(repo, issueNumber: 2, detectedAt: Now.AddHours(-1));

        StubEligibilityQuery eligibilityQuery = new(
            [new EligibleRepository(repo.Value, Position: 1, MaxConcurrentWorkers: 1, Host: "github.com")],
            new Dictionary<Guid, string>());

        IIssueQueries sut = BuildSut(eligibilityQuery);

        // Act
        IReadOnlyList<IssueSummary> result = await sut.GetActiveIssueSummariesAsync(
            repositoryId: null,
            states: null,
            TestContext.Current.CancellationToken);

        // Assert — queued comes first, then non-queued.
        result.Count.ShouldBe(2);
        result[0].State.ShouldBe("queued");
        result[1].State.ShouldBe("detected");
    }

    [Fact]
    public async Task WhenNonQueuedIssuesOnly_OrderedByDetectedAtDescending()
    {
        // Arrange
        MonitoredRepositoryId repo = MonitoredRepositoryId.New();
        DateTimeOffset earlier = Now.AddHours(-2);
        DateTimeOffset later = Now.AddHours(-1);

        SeedDetectedIssue(repo, issueNumber: 1, detectedAt: earlier);
        SeedDetectedIssue(repo, issueNumber: 2, detectedAt: later);

        IIssueQueries sut = BuildSut(new NullRepositoryEligibilityQuery());

        // Act
        IReadOnlyList<IssueSummary> result = await sut.GetActiveIssueSummariesAsync(
            repositoryId: null,
            states: null,
            TestContext.Current.CancellationToken);

        // Assert
        result.Count.ShouldBe(2);
        result[0].IssueNumber.ShouldBe(2);
        result[1].IssueNumber.ShouldBe(1);
    }

    [Fact]
    public async Task WhenEligibleRepoSaturatedAndBothIssuesQueued_BothRenderInKeyOrder()
    {
        // Arrange: repo R (limit 1) has 1 in-flight + 2 queued issues B (older) and D (newer).
        // Both B and D must render — capacity-deferred issues still have Queue Positions.
        MonitoredRepositoryId repoR = MonitoredRepositoryId.New();

        InProgressIssue inFlight = new IssueBuilder()
            .WithTransitionedAt(StartedTogether)
            .WithMonitoredRepositoryId(repoR)
            .WithIssueNumber(99)
            .InProgress();
        _dbContext.Set<Issue>().Add(inFlight);

        // B detected earlier → lower DispatchOrderKey → should render at Position 1.
        SeedQueuedIssue(repoR, issueNumber: 2, detectedAt: Now.AddHours(-3));
        // D detected later → higher DispatchOrderKey → should render at Position 2.
        SeedQueuedIssue(repoR, issueNumber: 4, detectedAt: Now.AddHours(-1));

        StubEligibilityQuery eligibilityQuery = new(
            [new EligibleRepository(repoR.Value, Position: 1, MaxConcurrentWorkers: 1, Host: "github.com")],
            new Dictionary<Guid, string>());

        IIssueQueries sut = BuildSut(eligibilityQuery);

        // Act
        IReadOnlyList<IssueSummary> result = await sut.GetActiveIssueSummariesAsync(
            repositoryId: null,
            states: null,
            TestContext.Current.CancellationToken);

        // Assert — B (older, issue 2) before D (newer, issue 4); both visible despite saturation.
        IReadOnlyList<IssueSummary> queued = result.Where(s => s.State == "queued").ToList();
        queued.Count.ShouldBe(2);
        queued[0].IssueNumber.ShouldBe(2);
        queued[1].IssueNumber.ShouldBe(4);
    }

    [Fact]
    public async Task WhenRepositoryIdFiltered_InFlightCountsStillUnfiltered()
    {
        // Arrange: repo R (limit 1) has 1 in-flight + 1 queued B.
        //          Repo S (limit 1) has 0 in-flight + 1 queued C.
        // Dashboard is filtered to repo R only (repositoryId = R).
        // Even though the view only shows repo R, B must still reflect R's real in-flight count
        // (headroom = 0), so B renders in the capacity-deferred section (still visible, Queue Position 1).
        MonitoredRepositoryId repoR = MonitoredRepositoryId.New();
        MonitoredRepositoryId repoS = MonitoredRepositoryId.New();

        // Seed in-flight for repo R.
        InProgressIssue inFlight = new IssueBuilder()
            .WithTransitionedAt(StartedTogether)
            .WithMonitoredRepositoryId(repoR)
            .WithIssueNumber(99)
            .InProgress();
        _dbContext.Set<Issue>().Add(inFlight);

        // Seed queued B on repo R.
        SeedQueuedIssue(repoR, issueNumber: 2, detectedAt: Now.AddHours(-2));

        // Seed queued C on repo S — not visible in this filtered view.
        SeedQueuedIssue(repoS, issueNumber: 3, detectedAt: Now.AddHours(-1));

        StubEligibilityQuery eligibilityQuery = new(
            [
                new EligibleRepository(repoR.Value, Position: 1, MaxConcurrentWorkers: 1, Host: "github.com"),
                new EligibleRepository(repoS.Value, Position: 2, MaxConcurrentWorkers: 1, Host: "github.com"),
            ],
            new Dictionary<Guid, string>());

        IIssueQueries sut = BuildSut(eligibilityQuery);

        // Act — filter to repo R only.
        IReadOnlyList<IssueSummary> result = await sut.GetActiveIssueSummariesAsync(
            repositoryId: repoR,
            states: null,
            TestContext.Current.CancellationToken);

        // Assert — only repo R's issues appear; B is present (capacity-deferred but rendered).
        // If in-flight count were filtered to repo R only, headroom would also be wrong context —
        // but the count IS correct because it is fetched unfiltered.
        IReadOnlyList<IssueSummary> queued = result.Where(s => s.State == "queued").ToList();
        queued.ShouldHaveSingleItem();
        queued[0].IssueNumber.ShouldBe(2);
    }

    [Fact]
    public async Task WhenGloballySaturatedAndHigherPriorityRepoHasInFlight_InFlightRepoComeFirst()
    {
        // Arrange: global max = 1. Repo R (limit 1, position 1) has 1 in-flight + 1 queued issue B.
        //          Repo S (limit 1, position 2) has 0 in-flight + 1 queued issue C.
        // ForForecast: total in-flight (1) >= globalMax (1) → global saturation.
        // Repo R gets forecast headroom 1 (assumes its in-flight worker finishes).
        // Repo S gets headroom 1 (no in-flight). Walk places repoR (position 1) before repoS (position 2).
        MonitoredRepositoryId repoR = MonitoredRepositoryId.New();
        MonitoredRepositoryId repoS = MonitoredRepositoryId.New();

        // Seed in-flight for repo R.
        InProgressIssue inFlight = new IssueBuilder()
            .WithTransitionedAt(StartedTogether)
            .WithMonitoredRepositoryId(repoR)
            .WithIssueNumber(99)
            .InProgress();
        _dbContext.Set<Issue>().Add(inFlight);

        // Seed queued issue B on repo R (higher-priority position 1).
        SeedQueuedIssue(repoR, issueNumber: 2, detectedAt: Now.AddHours(-2));

        // Seed queued issue C on idle repo S (lower-priority position 2).
        SeedQueuedIssue(repoS, issueNumber: 3, detectedAt: Now.AddHours(-1));

        StubEligibilityQuery eligibilityQuery = new(
            [
                new EligibleRepository(repoR.Value, Position: 1, MaxConcurrentWorkers: 1, Host: "github.com"),
                new EligibleRepository(repoS.Value, Position: 2, MaxConcurrentWorkers: 1, Host: "github.com"),
            ],
            new Dictionary<Guid, string>());

        // Explicit cap of 1 so that total in-flight (1) >= globalMax (1) triggers ForForecast saturation.
        IIssueQueries sut = BuildSut(eligibilityQuery, new FixedCapGlobalSettingsQueries(maxConcurrent: 1));

        // Act
        IReadOnlyList<IssueSummary> result = await sut.GetActiveIssueSummariesAsync(
            repositoryId: null,
            states: null,
            TestContext.Current.CancellationToken);

        // Assert — B (repoR, position 1, forecast headroom 1) precedes C (repoS, position 2).
        // ForForecast restores repoR's headroom because the global slot will open when its
        // in-flight worker finishes — the dashboard correctly predicts B is next to be claimed.
        IReadOnlyList<IssueSummary> queued = result.Where(s => s.State == "queued").ToList();
        queued.Count.ShouldBe(2);
        queued[0].IssueNumber.ShouldBe(2);
        queued[1].IssueNumber.ShouldBe(3);
    }

    /// <summary>
    /// Returns the configured set of eligible repositories (with positions) and eligibility statuses.
    /// </summary>
    private sealed class StubEligibilityQuery(
        IReadOnlyList<EligibleRepository> eligibleRepositories,
        IReadOnlyDictionary<Guid, string> eligibilityStatuses) : IRepositoryEligibilityQuery
    {
        public Task<RepositoryEligibilityInfo?> GetEligibilityAsync(
            Guid repositoryId,
            CancellationToken cancellationToken)
            => Task.FromResult<RepositoryEligibilityInfo?>(null);

        public Task<IReadOnlyList<EligibleRepository>> GetEligibleRepositoriesAsync(
            IReadOnlyCollection<Guid> repositoryIds,
            CancellationToken cancellationToken)
        {
            IReadOnlyList<EligibleRepository> eligible = eligibleRepositories
                .Where(r => repositoryIds.Contains(r.Id))
                .ToList();
            return Task.FromResult(eligible);
        }

        public Task<IReadOnlyDictionary<Guid, string>> GetEligibilityStatusesAsync(
            IReadOnlyCollection<Guid> repositoryIds,
            CancellationToken cancellationToken)
            => Task.FromResult(eligibilityStatuses);
    }
}
