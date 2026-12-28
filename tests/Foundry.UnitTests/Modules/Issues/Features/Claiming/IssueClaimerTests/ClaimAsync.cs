using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Issues.Features.Claiming;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Repositories;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Features.Claiming.IssueClaimerTests;

public sealed class ClaimAsync : IAsyncDisposable
{
    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;
    private readonly CapturingDomainEventDispatcher _domainEventDispatcher;
    private readonly CapturingIntegrationEventDispatcher _integrationEventDispatcher;

    private static readonly RepositoryDispatchInfo DefaultDispatchInfo = new(
        "owner/repo",
        new Uri("https://github.com/owner/repo.git"),
        "GITHUB_PAT",
        new WorkerProvider.GitHub(),
        "https://api.github.com/repos/owner/repo/issues",
        "github.com");

    public ClaimAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        DbContextOptions<FoundryDbContext> options = new DbContextOptionsBuilder<FoundryDbContext>()
            .UseSqlite(_connection)
            .Options;

        _dbContext = new FoundryDbContext(options);
        _dbContext.Database.EnsureCreated();
        _domainEventDispatcher = new CapturingDomainEventDispatcher();
        _integrationEventDispatcher = new CapturingIntegrationEventDispatcher();
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _dbContext.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private IssueClaimer BuildClaimer(IIntegrationEventDispatcher? integrationEventDispatcher = null)
    {
        return new IssueClaimer(
            _dbContext,
            new RepositoryRemovalQueries(_dbContext),
            integrationEventDispatcher ?? _integrationEventDispatcher,
            _domainEventDispatcher,
            TimeProvider.System);
    }

    private FreshQueuedIssue SeedQueuedIssue(MonitoredRepositoryId repositoryId, int issueNumber = 1, string title = "Add Health Check")
    {
        FreshQueuedIssue queued = new IssueBuilder()
            .WithMonitoredRepositoryId(repositoryId)
            .WithIssueNumber(issueNumber)
            .WithTitle(title)
            .FreshQueued();
        _dbContext.Set<Issue>().Add(queued);
        _dbContext.SaveChanges();
        _dbContext.ChangeTracker.Clear();
        return queued;
    }

    private RevisionQueuedIssue SeedRevisionQueuedIssue(MonitoredRepositoryId repositoryId, int issueNumber = 20)
    {
        RevisionQueuedIssue revisionQueued = new IssueBuilder()
            .WithMonitoredRepositoryId(repositoryId)
            .WithIssueNumber(issueNumber)
            .WithTitle($"Issue {issueNumber}")
            .WithBranchName($"feat/issue-{issueNumber}")
            .WithPullRequestUrl($"https://github.com/owner/repo/pull/{issueNumber}")
            .WithReviewComments([new ReviewComment("Please fix this.")])
            .RevisionQueued();
        _dbContext.Set<Issue>().Add(revisionQueued);
        _dbContext.SaveChanges();
        _dbContext.ChangeTracker.Clear();
        return revisionQueued;
    }

    private ContinuationQueuedIssue SeedContinuationQueuedIssue(
        MonitoredRepositoryId repositoryId,
        string branchName = "feat/10-fix")
    {
        ContinuableFailedIssue continuableFailed = new IssueBuilder()
            .WithMonitoredRepositoryId(repositoryId)
            .WithIssueNumber(10)
            .WithTitle("Issue 10")
            .WithBranchName(branchName)
            .WithFailureReason("Non-zero exit code: 1")
            .WithFailureCategory(FailureCategory.NonZeroExit)
            .ContinuableFailed();
        ContinuationQueuedIssue continuationQueued = continuableFailed.Retry(DateTimeOffset.UtcNow);
        _dbContext.Set<Issue>().Add(continuationQueued);
        _dbContext.SaveChanges();
        _dbContext.ChangeTracker.Clear();
        return continuationQueued;
    }

    [Fact]
    public async Task WhenTheRepositoryIsMonitored_ReturnsTrue()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = await SeedRepositoryAsync(removed: false);
        DispatchCandidate candidate = new(SeedQueuedIssue(repositoryId), DefaultDispatchInfo);

        // Act
        bool claimed = await BuildClaimer().ClaimAsync(candidate, WorkerRunId.New(), CancellationToken.None);

        // Assert
        claimed.ShouldBeTrue();
    }

    [Fact]
    public async Task WhenTheRepositoryIsRemoved_ReturnsFalseWithoutWriting()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = await SeedRepositoryAsync(removed: true);
        DispatchCandidate candidate = new(SeedQueuedIssue(repositoryId), DefaultDispatchInfo);

        // Act
        bool claimed = await BuildClaimer().ClaimAsync(candidate, WorkerRunId.New(), CancellationToken.None);

        // Assert
        claimed.ShouldBeFalse();
        _integrationEventDispatcher.DispatchedEvents.ShouldBeEmpty();
        _dbContext.ChangeTracker.Clear();
        (await _dbContext.Set<Issue>().SingleAsync(TestContext.Current.CancellationToken))
            .ShouldBeOfType<FreshQueuedIssue>();
    }

    private async Task<MonitoredRepositoryId> SeedRepositoryAsync(bool removed)
    {
        MonitoredRepository repository = MonitoredRepository.Create(
            RepositorySlug.Create("owner/repo").ValueOrThrow(),
            "github.com",
            null,
            0).ValueOrThrow();
        if (removed)
        {
            repository.Remove(DateTimeOffset.UtcNow);
        }

        _dbContext.Set<MonitoredRepository>().Add(repository);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();
        return repository.Id;
    }

    // Cycle 1: FreshQueuedIssue — issue transitions to InProgressIssue
    [Fact]
    public async Task WhenQueuedIssue_TransitionsToInProgress()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        FreshQueuedIssue queued = SeedQueuedIssue(repositoryId);
        DispatchCandidate candidate = new(queued, DefaultDispatchInfo);
        WorkerRunId workerRunId = WorkerRunId.New();
        IssueClaimer sut = BuildClaimer();

        // Act
        await sut.ClaimAsync(candidate, workerRunId, CancellationToken.None);

        // Assert
        _dbContext.ChangeTracker.Clear();
        Issue? issue = await _dbContext.Set<Issue>()
            .FirstOrDefaultAsync(
                i => i.MonitoredRepositoryId == repositoryId,
                TestContext.Current.CancellationToken);
        issue.ShouldBeOfType<InProgressIssue>();
    }

    // Cycle 2: FreshQueuedIssue — dispatches exactly one IssueClaimed event
    [Fact]
    public async Task WhenQueuedIssue_DispatchesExactlyOneIssueClaimedEvent()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        FreshQueuedIssue queued = SeedQueuedIssue(repositoryId);
        DispatchCandidate candidate = new(queued, DefaultDispatchInfo);
        WorkerRunId workerRunId = WorkerRunId.New();
        IssueClaimer sut = BuildClaimer();

        // Act
        await sut.ClaimAsync(candidate, workerRunId, CancellationToken.None);

        // Assert
        _integrationEventDispatcher.DispatchedEvents
            .OfType<IssueClaimed>()
            .ShouldHaveSingleItem();
    }

    // Cycle 3: FreshQueuedIssue — IssueClaimed payload has the correct branch name
    [Fact]
    public async Task WhenQueuedIssue_IssueClaimed_HasCorrectBranchName()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        FreshQueuedIssue queued = SeedQueuedIssue(repositoryId, issueNumber: 42, title: "Add Health Check");
        DispatchCandidate candidate = new(queued, DefaultDispatchInfo);
        WorkerRunId workerRunId = WorkerRunId.New();
        IssueClaimer sut = BuildClaimer();

        // Act
        await sut.ClaimAsync(candidate, workerRunId, CancellationToken.None);

        // Assert
        IssueClaimed claimed = _integrationEventDispatcher.DispatchedEvents
            .OfType<IssueClaimed>()
            .ShouldHaveSingleItem();
        claimed.Dispatch.BranchName.ShouldBe(BranchName.From("feat/42-add-health-check"));
    }

    // Cycle 4: FreshQueuedIssue — IssueClaimed payload has Fresh context
    [Fact]
    public async Task WhenQueuedIssue_IssueClaimed_HasFreshContext()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        FreshQueuedIssue queued = SeedQueuedIssue(repositoryId, issueNumber: 42, title: "Add Health Check");
        DispatchCandidate candidate = new(queued, DefaultDispatchInfo);
        WorkerRunId workerRunId = WorkerRunId.New();
        IssueClaimer sut = BuildClaimer();

        // Act
        await sut.ClaimAsync(candidate, workerRunId, CancellationToken.None);

        // Assert
        IssueClaimed claimed = _integrationEventDispatcher.DispatchedEvents
            .OfType<IssueClaimed>()
            .ShouldHaveSingleItem();
        claimed.Dispatch.Context.ShouldBeOfType<DispatchContext.Fresh>();
    }

    // Cycle 5: FreshQueuedIssue — IssueClaimed payload has correct provider
    [Fact]
    public async Task WhenQueuedIssue_IssueClaimed_HasCorrectProvider()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        FreshQueuedIssue queued = SeedQueuedIssue(repositoryId);
        RepositoryDispatchInfo gitLabInfo = new(
            "owner/repo",
            new Uri("https://gitlab.com/owner/repo.git"),
            "GITLAB_PAT",
            new WorkerProvider.GitLab(),
            "https://gitlab.com/api/v4/projects/owner%2Frepo/issues",
            "gitlab.com");
        DispatchCandidate candidate = new(queued, gitLabInfo);
        WorkerRunId workerRunId = WorkerRunId.New();
        IssueClaimer sut = BuildClaimer();

        // Act
        await sut.ClaimAsync(candidate, workerRunId, CancellationToken.None);

        // Assert
        IssueClaimed claimed = _integrationEventDispatcher.DispatchedEvents
            .OfType<IssueClaimed>()
            .ShouldHaveSingleItem();
        claimed.Dispatch.Provider.ShouldBeOfType<WorkerProvider.GitLab>();
    }

    // Cycle 6: RevisionQueuedIssue — issue transitions to RevisionInProgressIssue
    [Fact]
    public async Task WhenRevisionQueuedIssue_TransitionsToRevisionInProgress()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        RevisionQueuedIssue revisionQueued = SeedRevisionQueuedIssue(repositoryId);
        DispatchCandidate candidate = new(revisionQueued, DefaultDispatchInfo);
        WorkerRunId workerRunId = WorkerRunId.New();
        IssueClaimer sut = BuildClaimer();

        // Act
        await sut.ClaimAsync(candidate, workerRunId, CancellationToken.None);

        // Assert
        _dbContext.ChangeTracker.Clear();
        Issue? issue = await _dbContext.Set<Issue>()
            .FirstOrDefaultAsync(
                i => i.MonitoredRepositoryId == repositoryId,
                TestContext.Current.CancellationToken);
        issue.ShouldBeOfType<RevisionInProgressIssue>();
    }

    // Cycle 7: RevisionQueuedIssue — IssueClaimed payload has Revision context
    [Fact]
    public async Task WhenRevisionQueuedIssue_IssueClaimed_HasRevisionContext()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        RevisionQueuedIssue revisionQueued = SeedRevisionQueuedIssue(repositoryId, issueNumber: 20);
        DispatchCandidate candidate = new(revisionQueued, DefaultDispatchInfo);
        WorkerRunId workerRunId = WorkerRunId.New();
        IssueClaimer sut = BuildClaimer();

        // Act
        await sut.ClaimAsync(candidate, workerRunId, CancellationToken.None);

        // Assert
        IssueClaimed claimed = _integrationEventDispatcher.DispatchedEvents
            .OfType<IssueClaimed>()
            .ShouldHaveSingleItem();
        claimed.Dispatch.Context.ShouldBeOfType<DispatchContext.Revision>();
    }

    // Cycle 8: RevisionQueuedIssue — IssueClaimed payload has correct branch name from aggregate
    [Fact]
    public async Task WhenRevisionQueuedIssue_IssueClaimed_HasCorrectBranchName()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        RevisionQueuedIssue revisionQueued = SeedRevisionQueuedIssue(repositoryId, issueNumber: 20);
        DispatchCandidate candidate = new(revisionQueued, DefaultDispatchInfo);
        WorkerRunId workerRunId = WorkerRunId.New();
        IssueClaimer sut = BuildClaimer();

        // Act
        await sut.ClaimAsync(candidate, workerRunId, CancellationToken.None);

        // Assert
        IssueClaimed claimed = _integrationEventDispatcher.DispatchedEvents
            .OfType<IssueClaimed>()
            .ShouldHaveSingleItem();
        claimed.Dispatch.BranchName.ShouldBe(BranchName.From("feat/issue-20"));
    }

    // Cycle 9: ContinuationQueuedIssue — issue transitions to InProgressIssue
    [Fact]
    public async Task WhenContinuationQueuedIssue_TransitionsToInProgress()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        ContinuationQueuedIssue continuationQueued = SeedContinuationQueuedIssue(repositoryId, branchName: "feat/10-fix");
        DispatchCandidate candidate = new(continuationQueued, DefaultDispatchInfo);
        WorkerRunId workerRunId = WorkerRunId.New();
        IssueClaimer sut = BuildClaimer();

        // Act
        await sut.ClaimAsync(candidate, workerRunId, CancellationToken.None);

        // Assert
        _dbContext.ChangeTracker.Clear();
        Issue? issue = await _dbContext.Set<Issue>()
            .FirstOrDefaultAsync(
                i => i.MonitoredRepositoryId == repositoryId,
                TestContext.Current.CancellationToken);
        issue.ShouldBeOfType<InProgressIssue>();
    }

    // Cycle 10: ContinuationQueuedIssue — IssueClaimed payload has Continuation context
    [Fact]
    public async Task WhenContinuationQueuedIssue_IssueClaimed_HasContinuationContext()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        ContinuationQueuedIssue continuationQueued = SeedContinuationQueuedIssue(repositoryId, branchName: "feat/103-fix");
        DispatchCandidate candidate = new(continuationQueued, DefaultDispatchInfo);
        WorkerRunId workerRunId = WorkerRunId.New();
        IssueClaimer sut = BuildClaimer();

        // Act
        await sut.ClaimAsync(candidate, workerRunId, CancellationToken.None);

        // Assert
        IssueClaimed claimed = _integrationEventDispatcher.DispatchedEvents
            .OfType<IssueClaimed>()
            .ShouldHaveSingleItem();
        DispatchContext.Continuation context = claimed.Dispatch.Context.ShouldBeOfType<DispatchContext.Continuation>();
        context.BranchName.ShouldBe("feat/103-fix");
    }

    // Cycle 11: ContinuationQueuedIssue — IssueClaimed payload has correct branch name from aggregate
    [Fact]
    public async Task WhenContinuationQueuedIssue_IssueClaimed_HasCorrectBranchName()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        ContinuationQueuedIssue continuationQueued = SeedContinuationQueuedIssue(repositoryId, branchName: "feat/103-fix");
        DispatchCandidate candidate = new(continuationQueued, DefaultDispatchInfo);
        WorkerRunId workerRunId = WorkerRunId.New();
        IssueClaimer sut = BuildClaimer();

        // Act
        await sut.ClaimAsync(candidate, workerRunId, CancellationToken.None);

        // Assert
        IssueClaimed claimed = _integrationEventDispatcher.DispatchedEvents
            .OfType<IssueClaimed>()
            .ShouldHaveSingleItem();
        claimed.Dispatch.BranchName.ShouldBe(BranchName.From("feat/103-fix"));
    }

    // Cycle 12: FreshQueuedIssue — IssueClaimed dispatch has IssueApiUrl built from base + issue number
    [Fact]
    public async Task WhenQueuedIssue_IssueClaimed_IssueApiUrlIsBaseJoinedWithIssueNumber()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        FreshQueuedIssue queued = SeedQueuedIssue(repositoryId, issueNumber: 42, title: "Add Health Check");
        DispatchCandidate candidate = new(queued, DefaultDispatchInfo);
        WorkerRunId workerRunId = WorkerRunId.New();
        IssueClaimer sut = BuildClaimer();

        // Act
        await sut.ClaimAsync(candidate, workerRunId, CancellationToken.None);

        // Assert
        IssueClaimed claimed = _integrationEventDispatcher.DispatchedEvents
            .OfType<IssueClaimed>()
            .ShouldHaveSingleItem();
        claimed.Dispatch.IssueApiUrl.ShouldBe(DefaultDispatchInfo.IssueApiUrlBase + "/42");
    }

    private const string Head = "4f2c9e1a7b3d5f6e8a0c2b4d6f8e0a1c3b5d7f9e";

    private static readonly DateTimeOffset Now = new(2026, 11, 26, 10, 0, 0, TimeSpan.Zero);

    private static FreshQueuedIssue TriagedRoutine(MonitoredRepositoryId repositoryId) =>
        (FreshQueuedIssue)new IssueBuilder()
            .WithMonitoredRepositoryId(repositoryId)
            .TriageInProgress()
            .MarkReady(
                new TriageVerdict.Ready(IssueKind.Feature, Now, ImplementDemand.Routine, "none", ScreenshotRequirement.Required, "Adds a dialog."),
                [],
                Now);

    private static RevisionQueuedIssue EscalatedFromRoutine(MonitoredRepositoryId repositoryId) =>
        (RevisionQueuedIssue)TriagedRoutine(repositoryId)
            .Claim(WorkerRunId.New(), Now)
            .MarkRebasePending("feat/1-test", "https://github.com/owner/repo/pull/1", Now, Now)
            .MarkChecksPending(new RebaseOutcome.UpToDate(), Now)
            .ResolveVerdict(new ChecksOutcome.Passed(), autoMerge: false, reviewPullRequests: true, Head, Now)
            .ShouldBeOfType<ReviewQueuedIssue>()
            .Claim(WorkerRunId.New(), Now)
            .ResolveVerdict(
                ReviewVerdictOutcome.ChangesRequested,
                patchId: null,
                new RevisionTrigger.ReviewFindings([], [], ReviewTestsAssessment.Missing, "No test covers the change."),
                Now);

    private async Task<QueuedIssue> SeedAndReloadAsync(QueuedIssue issue)
    {
        _dbContext.Set<Issue>().Add(issue);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();
        return (QueuedIssue)await _dbContext.Set<Issue>()
            .AsNoTracking()
            .SingleAsync(i => i.Id == issue.Id, TestContext.Current.CancellationToken);
    }

    private async Task<ClaimedIssueDispatch> ClaimDispatchAsync(QueuedIssue issue)
    {
        await BuildClaimer().ClaimAsync(new DispatchCandidate(issue, DefaultDispatchInfo), WorkerRunId.New(), CancellationToken.None);
        return _integrationEventDispatcher.DispatchedEvents.OfType<IssueClaimed>().ShouldHaveSingleItem().Dispatch;
    }

    [Fact]
    public async Task WhenAFreshRunIsClaimedForARoutineIssue_TheClaimCarriesRoutine()
    {
        // Arrange
        QueuedIssue queued = await SeedAndReloadAsync(TriagedRoutine(MonitoredRepositoryId.New()));

        // Act
        ClaimedIssueDispatch dispatch = await ClaimDispatchAsync(queued);

        // Assert
        dispatch.Demand.ShouldBe(ImplementDemand.Routine);
    }

    [Fact]
    public async Task WhenAFreshRunIsClaimedWithoutAVerdict_TheClaimCarriesDemanding()
    {
        // Arrange
        QueuedIssue queued = await SeedAndReloadAsync(new IssueBuilder().FreshQueued());

        // Act
        ClaimedIssueDispatch dispatch = await ClaimDispatchAsync(queued);

        // Assert
        dispatch.Demand.ShouldBe(ImplementDemand.Demanding);
    }

    [Fact]
    public async Task WhenAContinuationIsClaimed_TheClaimCarriesTheIssuesDemand()
    {
        // Arrange
        QueuedIssue queued = await SeedAndReloadAsync(
            new IssueBuilder().WithFailureCategory(FailureCategory.NonZeroExit).ContinuationQueued());

        // Act
        ClaimedIssueDispatch dispatch = await ClaimDispatchAsync(queued);

        // Assert
        dispatch.Demand.ShouldBe(ImplementDemand.Demanding);
    }

    [Fact]
    public async Task WhenARevisionIsClaimedAfterEscalation_TheClaimCarriesDemandingOverARoutineVerdict()
    {
        // Arrange
        QueuedIssue queued = await SeedAndReloadAsync(EscalatedFromRoutine(MonitoredRepositoryId.New()));

        // Act
        ClaimedIssueDispatch dispatch = await ClaimDispatchAsync(queued);

        // Assert
        queued.ShouldSatisfyAllConditions(
            () => queued.TriageVerdict.ShouldBeOfType<TriageVerdict.Ready>().Demand.ShouldBe(ImplementDemand.Routine),
            () => queued.DemandEscalated.ShouldBeTrue(),
            () => dispatch.Demand.ShouldBe(ImplementDemand.Demanding));
    }

    [Fact]
    public async Task WhenARebaseConflictRevisionIsClaimedAfterEscalation_TheClaimStillCarriesDemanding()
    {
        // Arrange
        RevisionQueuedIssue conflict = EscalatedFromRoutine(MonitoredRepositoryId.New())
            .Claim(WorkerRunId.New(), Now)
            .MarkRebasePending(Now, Now)
            .ResolveConflict(Now);
        QueuedIssue queued = await SeedAndReloadAsync(conflict);

        // Act
        ClaimedIssueDispatch dispatch = await ClaimDispatchAsync(queued);

        // Assert
        queued.ShouldSatisfyAllConditions(
            () => ((RevisionQueuedIssue)queued).Trigger.ShouldBeOfType<RevisionTrigger.RebaseConflict>(),
            () => dispatch.Demand.ShouldBe(ImplementDemand.Demanding));
    }

    [Fact]
    public async Task WhenATriageRunIsClaimed_TheClaimCarriesNoDemand()
    {
        // Arrange
        QueuedIssue queued = await SeedAndReloadAsync(new IssueBuilder().TriageQueued());

        // Act
        ClaimedIssueDispatch dispatch = await ClaimDispatchAsync(queued);

        // Assert
        dispatch.Demand.ShouldBeNull();
    }

    [Fact]
    public async Task WhenAReviewRunIsClaimed_TheClaimCarriesNoDemand()
    {
        // Arrange
        QueuedIssue queued = await SeedAndReloadAsync(new IssueBuilder().ReviewQueued());

        // Act
        ClaimedIssueDispatch dispatch = await ClaimDispatchAsync(queued);

        // Assert
        dispatch.Demand.ShouldBeNull();
    }

    [Fact]
    public async Task WhenAFreshRunIsClaimedForAnIssueRequiringScreenshots_TheClaimCarriesRequired()
    {
        // Arrange
        QueuedIssue queued = await SeedAndReloadAsync(TriagedRoutine(MonitoredRepositoryId.New()));

        // Act
        ClaimedIssueDispatch dispatch = await ClaimDispatchAsync(queued);

        // Assert
        dispatch.Screenshots.ShouldBe(ScreenshotRequirement.Required);
    }

    [Fact]
    public async Task WhenAFreshRunIsClaimedWithoutAVerdict_TheClaimCarriesNoScreenshots()
    {
        // Arrange
        QueuedIssue queued = await SeedAndReloadAsync(new IssueBuilder().FreshQueued());

        // Act
        ClaimedIssueDispatch dispatch = await ClaimDispatchAsync(queued);

        // Assert
        dispatch.Screenshots.ShouldBe(ScreenshotRequirement.None);
    }

    [Fact]
    public async Task WhenARevisionIsClaimedAfterEscalation_TheClaimKeepsTheVerdictsScreenshots()
    {
        // Arrange
        QueuedIssue queued = await SeedAndReloadAsync(EscalatedFromRoutine(MonitoredRepositoryId.New()));

        // Act
        ClaimedIssueDispatch dispatch = await ClaimDispatchAsync(queued);

        // Assert
        dispatch.ShouldSatisfyAllConditions(
            () => dispatch.Demand.ShouldBe(ImplementDemand.Demanding),
            () => dispatch.Screenshots.ShouldBe(ScreenshotRequirement.Required));
    }

    [Fact]
    public async Task WhenATriageRunIsClaimed_TheClaimCarriesNoScreenshots()
    {
        // Arrange
        QueuedIssue queued = await SeedAndReloadAsync(new IssueBuilder().TriageQueued());

        // Act
        ClaimedIssueDispatch dispatch = await ClaimDispatchAsync(queued);

        // Assert
        dispatch.Screenshots.ShouldBeNull();
    }

    [Fact]
    public async Task WhenAReviewRunIsClaimed_TheClaimCarriesNoScreenshots()
    {
        // Arrange
        QueuedIssue queued = await SeedAndReloadAsync(new IssueBuilder().ReviewQueued());

        // Act
        ClaimedIssueDispatch dispatch = await ClaimDispatchAsync(queued);

        // Assert
        dispatch.Screenshots.ShouldBeNull();
    }

    private static readonly string[] Items = ["The post-merge steps under Notes.", "The commands run (AC 8)."];

    private static FreshQueuedIssue TriagedWithItems(MonitoredRepositoryId repositoryId) =>
        (FreshQueuedIssue)new IssueBuilder()
            .WithMonitoredRepositoryId(repositoryId)
            .TriageInProgress()
            .MarkReady(new TriageVerdict.Ready(IssueKind.Feature, Now, descriptionItems: Items), [], Now);

    [Fact]
    public async Task WhenAFreshRunIsClaimed_TheClaimCarriesTheVerdictsDescriptionItemsInOrder()
    {
        // Arrange
        QueuedIssue queued = await SeedAndReloadAsync(TriagedWithItems(MonitoredRepositoryId.New()));

        // Act
        ClaimedIssueDispatch dispatch = await ClaimDispatchAsync(queued);

        // Assert
        dispatch.DescriptionItems.ShouldBe(Items);
    }

    [Fact]
    public async Task WhenARevisionIsClaimed_TheClaimCarriesTheVerdictsDescriptionItems()
    {
        // Arrange
        QueuedIssue queued = await SeedAndReloadAsync(
            TriagedWithItems(MonitoredRepositoryId.New())
            .Claim(WorkerRunId.New(), Now)
            .MarkRebasePending("feat/1-test", "https://github.com/owner/repo/pull/1", Now, Now)
            .MarkChecksPending(new RebaseOutcome.UpToDate(), Now)
            .ResolveVerdict(new ChecksOutcome.Passed(), autoMerge: false, reviewPullRequests: true, Head, Now)
            .ShouldBeOfType<ReviewQueuedIssue>()
            .Claim(WorkerRunId.New(), Now)
            .ResolveVerdict(
                ReviewVerdictOutcome.ChangesRequested,
                patchId: null,
                new RevisionTrigger.ReviewFindings([], [], ReviewTestsAssessment.Missing, "No test covers the change."),
                Now)
            .ShouldBeOfType<RevisionQueuedIssue>());

        // Act
        ClaimedIssueDispatch dispatch = await ClaimDispatchAsync(queued);

        // Assert
        dispatch.ShouldSatisfyAllConditions(
            () => dispatch.Context.ShouldBeOfType<DispatchContext.Revision>(),
            () => dispatch.DescriptionItems.ShouldBe(Items));
    }

    [Fact]
    public async Task WhenAContinuationIsClaimed_TheClaimCarriesTheVerdictsDescriptionItems()
    {
        // Arrange
        QueuedIssue queued = await SeedAndReloadAsync(
            TriagedWithItems(MonitoredRepositoryId.New())
                .Claim(WorkerRunId.New(), Now)
                .MarkContinuableFailed("feat/1-test", "Container exited with code 1", FailureCategory.NonZeroExit, Now)
                .Retry(Now));

        // Act
        ClaimedIssueDispatch dispatch = await ClaimDispatchAsync(queued);

        // Assert
        dispatch.ShouldSatisfyAllConditions(
            () => dispatch.Context.ShouldBeOfType<DispatchContext.Continuation>(),
            () => dispatch.DescriptionItems.ShouldBe(Items));
    }

    [Fact]
    public async Task WhenAFreshRunIsClaimedWithoutAVerdict_TheClaimCarriesNoDescriptionItems()
    {
        // Arrange
        QueuedIssue queued = await SeedAndReloadAsync(new IssueBuilder().FreshQueued());

        // Act
        ClaimedIssueDispatch dispatch = await ClaimDispatchAsync(queued);

        // Assert
        dispatch.DescriptionItems.ShouldNotBeNull().ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenATriageRunIsClaimed_TheClaimCarriesNoDescriptionItems()
    {
        // Arrange
        QueuedIssue queued = await SeedAndReloadAsync(new IssueBuilder().TriageQueued());

        // Act
        ClaimedIssueDispatch dispatch = await ClaimDispatchAsync(queued);

        // Assert
        dispatch.DescriptionItems.ShouldBeNull();
    }

    [Fact]
    public async Task WhenAReviewRunIsClaimed_TheClaimCarriesNoDescriptionItems()
    {
        // Arrange
        QueuedIssue queued = await SeedAndReloadAsync(new IssueBuilder().ReviewQueued());

        // Act
        ClaimedIssueDispatch dispatch = await ClaimDispatchAsync(queued);

        // Assert
        dispatch.DescriptionItems.ShouldBeNull();
    }

    private sealed class CapturingIntegrationEventDispatcher : IIntegrationEventDispatcher
    {
        private readonly List<IIntegrationEvent> _events = [];

        public IReadOnlyList<IIntegrationEvent> DispatchedEvents => _events;

        public Task DispatchAsync(IEnumerable<IIntegrationEvent> events, CancellationToken cancellationToken)
        {
            _events.AddRange(events);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task WhenClaimed_TheTransitionRowRecordsTheClaimedRun()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = await SeedRepositoryAsync(removed: false);
        QueuedIssue queued = SeedQueuedIssue(repositoryId);
        WorkerRunId workerRunId = WorkerRunId.New();

        // Act
        await BuildClaimer().ClaimAsync(new DispatchCandidate(queued, DefaultDispatchInfo), workerRunId, CancellationToken.None);

        // Assert
        IssueStepTransition row = await TransitionLogReader.LastAsync(_dbContext, queued.Id);
        (row.State, row.Actor, row.WorkerRunId).ShouldBe(("in_progress", TransitionActor.System, (WorkerRunId?)workerRunId));
    }
}
