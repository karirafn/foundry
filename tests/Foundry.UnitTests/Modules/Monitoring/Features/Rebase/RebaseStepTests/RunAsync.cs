using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Commands;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Providers;
using Foundry.Modules.Monitoring.Features.Providers.Checks;
using Foundry.Modules.Monitoring.Features.Providers.Comments;
using Foundry.Modules.Monitoring.Features.Providers.Feedback;
using Foundry.Modules.Monitoring.Features.Rebase;
using Foundry.Modules.Monitoring.Features.Webhooks.Nudges;
using Foundry.Modules.Workers.Contracts.Commands;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Features.Rebase.RebaseStepTests;

/// <summary>
/// Tests for the rebase step (ADR 0087): each test drives one path from a rebase-pending issue to a
/// <see cref="RebaseResolved"/> outcome, a Branch Rebaser request, or a retry.
/// </summary>
public sealed class RunAsync : IAsyncDisposable
{
    private const string PrUrl = "https://github.com/owner/repo/pull/99";
    private const string Branch = "feat/42-thing";
    private const string OldHead = "1111111111111111111111111111111111111111";
    private const int IssueNumber = 42;

    private static readonly DateTimeOffset EnteredAt = new(2026, 11, 4, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Now = EnteredAt.AddSeconds(5);

    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;
    private readonly CapturingIntegrationEventDispatcher _dispatcher = new();
    private readonly WebhookNudgeQueue _nudgeQueue = new(NullLogger<WebhookNudgeQueue>.Instance);
    private readonly ScriptedProvider _provider = new();
    private readonly RecordingBranchRebaser _rebaser = new();

    public RunAsync()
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

    private MonitoredRepository SeedRepository(bool rebaseAfterRun = true)
    {
        MonitoredRepository repository = MonitoredRepository.Create(
            RepositorySlug.Create("owner/repo").ValueOrThrow(),
            "github.com",
            null,
            rebaseAfterRun: rebaseAfterRun).ValueOrThrow();
        _dbContext.Set<MonitoredRepository>().Add(repository);
        _dbContext.SaveChanges();
        return repository;
    }

    private static RebasePendingIssueInfo Pending(bool checkOnly = false, DateTimeOffset? enteredAt = null) =>
        new(IssueNumber, PrUrl, enteredAt ?? EnteredAt, checkOnly, Branch);

    private RebaseStep BuildSut(params RebasePendingIssueInfo[] pending) =>
        new(
            new StubIssueQueries(pending.Length == 0 ? [Pending()] : pending),
            _dbContext,
            _dispatcher,
            _rebaser,
            _nudgeQueue,
            NullLogger<RebaseStep>.Instance);

    private RebaseResolved SingleResolved() =>
        _dispatcher.DispatchedEvents.OfType<RebaseResolved>().ShouldHaveSingleItem();

    private PendingRebase LoadProgress()
    {
        _dbContext.ChangeTracker.Clear();
        return _dbContext.Set<PendingRebase>().Single();
    }

    private List<Nudge> DrainNudges()
    {
        List<Nudge> nudges = [];
        while (_nudgeQueue.Reader.TryRead(out Nudge nudge))
        {
            nudges.Add(nudge);
        }

        return nudges;
    }

    private static Result<bool> Behind() => Result<bool>.Ok(false);

    private static Result<bool> UpToDate() => Result<bool>.Ok(true);

    [Fact]
    public async Task WhenRebaseAfterRunIsOff_ResolvesDisabledWithoutProviderCalls()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository(rebaseAfterRun: false);

        // Act
        await BuildSut().RunAsync(repository, _provider, null, Now, TestContext.Current.CancellationToken);

        // Assert
        RebaseResolved resolved = SingleResolved();
        resolved.ShouldSatisfyAllConditions(
            () => resolved.RepositoryId.ShouldBe(repository.Id),
            () => resolved.IssueNumber.ShouldBe(IssueNumber),
            () => resolved.Outcome.ShouldBe("disabled"),
            () => resolved.Reason.ShouldBeNull());
        _provider.AncestryCalls.ShouldBeEmpty();
        _provider.IsClosedCalls.ShouldBe(0);
        _rebaser.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenBranchHoldsTheDefaultBranchHead_ResolvesUpToDateWithoutARebaseRequest()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        _provider.Ancestry.Enqueue(UpToDate());

        // Act
        await BuildSut().RunAsync(repository, _provider, null, Now, TestContext.Current.CancellationToken);

        // Assert
        SingleResolved().Outcome.ShouldBe("up_to_date");
        _provider.AncestryCalls.ShouldHaveSingleItem().ShouldBe(("HEAD", Branch));
        _rebaser.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenBehind_RequestsARebaseOfTheBranchForTheEpisodeAndWaits()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        _provider.Ancestry.Enqueue(Behind());

        // Act
        await BuildSut().RunAsync(repository, _provider, null, Now, TestContext.Current.CancellationToken);

        // Assert
        _rebaser.Requests.ShouldHaveSingleItem().ShouldBe((repository.Id, IssueNumber, EnteredAt, Branch));
        _dispatcher.DispatchedEvents.OfType<RebaseResolved>().ShouldBeEmpty();
        PendingRebase progress = LoadProgress();
        progress.ShouldSatisfyAllConditions(
            () => progress.RequestedAt.ShouldBe(Now),
            () => progress.IsResolved.ShouldBeFalse());
        Nudge backstop = DrainNudges().ShouldHaveSingleItem();
        backstop.ShouldSatisfyAllConditions(
            () => backstop.Key.Pass.ShouldBe(NudgePass.Rebase),
            () => backstop.Key.IssueNumber.ShouldBe(IssueNumber),
            () => backstop.NotBefore.ShouldBe(Now + PendingRebase.LostRequestTimeout));
    }

    [Fact]
    public async Task WhenARequestIsOutstanding_DoesNotReadOrRequestAgainBeforeTheLostRequestTimeout()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        _provider.Ancestry.Enqueue(Behind());
        RebaseStep sut = BuildSut();
        await sut.RunAsync(repository, _provider, null, Now, TestContext.Current.CancellationToken);

        // Act
        await sut.RunAsync(
            repository,
            _provider,
            null,
            Now + PendingRebase.LostRequestTimeout - TimeSpan.FromSeconds(1),
            TestContext.Current.CancellationToken);

        // Assert
        _rebaser.Requests.Count.ShouldBe(1);
        _provider.AncestryCalls.Count.ShouldBe(1);
        _dispatcher.DispatchedEvents.OfType<RebaseResolved>().ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenNoOutcomeArrivesWithinTheLostRequestTimeout_RequestsAgainWithoutSpendingABudget()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        _provider.Ancestry.Enqueue(Behind());
        _provider.Ancestry.Enqueue(Behind());
        RebaseStep sut = BuildSut();
        await sut.RunAsync(repository, _provider, null, Now, TestContext.Current.CancellationToken);
        DateTimeOffset later = Now + PendingRebase.LostRequestTimeout;

        // Act
        await sut.RunAsync(repository, _provider, null, later, TestContext.Current.CancellationToken);

        // Assert
        _rebaser.Requests.Count.ShouldBe(2);
        PendingRebase progress = LoadProgress();
        progress.ShouldSatisfyAllConditions(
            () => progress.RequestedAt.ShouldBe(later),
            () => progress.TransientFailures.ShouldBe(0),
            () => progress.StaleHeadAttempts.ShouldBe(0));
    }

    [Fact]
    public async Task WhenTheBranchCaughtUpBeforeTheLostRequestTimeout_ResolvesUpToDateOnTheNextPass()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        _provider.Ancestry.Enqueue(Behind());
        _provider.Ancestry.Enqueue(UpToDate());
        RebaseStep sut = BuildSut();
        await sut.RunAsync(repository, _provider, null, Now, TestContext.Current.CancellationToken);

        // Act
        await sut.RunAsync(
            repository,
            _provider,
            null,
            Now + PendingRebase.LostRequestTimeout,
            TestContext.Current.CancellationToken);

        // Assert
        SingleResolved().Outcome.ShouldBe("up_to_date");
        _rebaser.Requests.Count.ShouldBe(1);
    }

    [Fact]
    public async Task WhenProgressSurvivesARestart_DoesNotRequestAgainBeforeTheLostRequestTimeout()
    {
        // Arrange — the first step requested the rebase; a new step instance (a restarted host) picks it up.
        MonitoredRepository repository = SeedRepository();
        _provider.Ancestry.Enqueue(Behind());
        await BuildSut().RunAsync(repository, _provider, null, Now, TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        await BuildSut().RunAsync(repository, _provider, null, Now.AddMinutes(1), TestContext.Current.CancellationToken);

        // Assert
        _rebaser.Requests.Count.ShouldBe(1);
        DrainNudges().Last().NotBefore.ShouldBe(Now + PendingRebase.LostRequestTimeout);
    }

    [Fact]
    public async Task WhenAStaleHeadOrTransientOutcomeClearedTheRequest_RequestsAgainOnTheNextPass()
    {
        // Arrange — the completion handler cleared the request after a stale head.
        MonitoredRepository repository = SeedRepository();
        _provider.Ancestry.Enqueue(Behind());
        _provider.Ancestry.Enqueue(Behind());
        RebaseStep sut = BuildSut();
        await sut.RunAsync(repository, _provider, null, Now, TestContext.Current.CancellationToken);
        PendingRebase tracked = _dbContext.Set<PendingRebase>().Single();
        tracked.RecordStaleHead(RebaseStep.MaxStaleHeadAttempts);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        // Act
        await sut.RunAsync(repository, _provider, null, Now.AddSeconds(10), TestContext.Current.CancellationToken);

        // Assert
        _rebaser.Requests.Count.ShouldBe(2);
        LoadProgress().StaleHeadAttempts.ShouldBe(1);
    }

    [Fact]
    public async Task WhenTheBranchIsGone_ResolvesSkippedNotFound()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        _provider.Ancestry.Enqueue(Result<bool>.Fail(RunPublishingErrors.RefNotFound("compare: a ref does not exist.")));

        // Act
        await BuildSut().RunAsync(repository, _provider, null, Now, TestContext.Current.CancellationToken);

        // Assert
        RebaseResolved resolved = SingleResolved();
        resolved.Outcome.ShouldBe("skipped");
        resolved.Reason.ShouldBe(RebaseSkipReasons.NotFound);
        _rebaser.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenTheAncestryReadFailsTransiently_BacksOffAndNudgesLater()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        _provider.Ancestry.Enqueue(Result<bool>.Fail(RunPublishingErrors.Transient("502")));

        // Act
        await BuildSut().RunAsync(repository, _provider, null, Now, TestContext.Current.CancellationToken);

        // Assert
        _dispatcher.DispatchedEvents.OfType<RebaseResolved>().ShouldBeEmpty();
        _rebaser.Requests.ShouldBeEmpty();
        PendingRebase progress = LoadProgress();
        progress.TransientFailures.ShouldBe(1);
        progress.NextAttemptAt.ShouldNotBeNull().ShouldBeGreaterThan(Now);
        DrainNudges().ShouldHaveSingleItem().NotBefore.ShouldBe(progress.NextAttemptAt);
    }

    [Theory]
    [InlineData(RunPublishingErrors.PermanentCode)]
    [InlineData(RunPublishingErrors.RejectedCode)]
    public async Task WhenTheAncestryReadFailsPermanently_FollowsTheTransientBackoff(string code)
    {
        // Arrange — a provider without an ancestry read keeps the default, which fails permanently.
        MonitoredRepository repository = SeedRepository();
        _provider.Ancestry.Enqueue(Result<bool>.Fail(new Error(code, "This provider does not support comparing refs.")));

        // Act
        await BuildSut().RunAsync(repository, _provider, null, Now, TestContext.Current.CancellationToken);

        // Assert
        _dispatcher.DispatchedEvents.OfType<RebaseResolved>().ShouldBeEmpty();
        LoadProgress().TransientFailures.ShouldBe(1);
    }

    [Fact]
    public async Task WhenBackingOff_DoesNotCallTheProviderBeforeTheNextAttempt()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        _provider.Ancestry.Enqueue(Result<bool>.Fail(RunPublishingErrors.Transient("502")));
        RebaseStep sut = BuildSut();
        await sut.RunAsync(repository, _provider, null, Now, TestContext.Current.CancellationToken);

        // Act
        await sut.RunAsync(repository, _provider, null, Now.AddSeconds(1), TestContext.Current.CancellationToken);

        // Assert
        _provider.AncestryCalls.Count.ShouldBe(1);
    }

    [Fact]
    public async Task WhenTransientFailuresExhaustTheBudget_ResolvesSkippedProviderError()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        RebaseStep sut = BuildSut();
        DateTimeOffset now = Now;

        // Act
        for (int attempt = 0; attempt < PendingRebase.MaxTransientFailures; attempt++)
        {
            _provider.Ancestry.Enqueue(Result<bool>.Fail(RunPublishingErrors.Transient("rate limited")));
            await sut.RunAsync(repository, _provider, null, now, TestContext.Current.CancellationToken);
            now = now.AddHours(1);
        }

        // Assert
        RebaseResolved resolved = SingleResolved();
        resolved.Outcome.ShouldBe("skipped");
        resolved.Reason.ShouldBe(RebaseSkipReasons.ProviderError);
    }

    [Fact]
    public async Task WhenHttpRequestThrows_TreatsItAsTransient()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        _provider.ThrowOnAncestry = new HttpRequestException("connection reset");

        // Act
        await BuildSut().RunAsync(repository, _provider, null, Now, TestContext.Current.CancellationToken);

        // Assert
        _dispatcher.DispatchedEvents.ShouldBeEmpty();
        LoadProgress().TransientFailures.ShouldBe(1);
    }

    [Fact]
    public async Task WhenAlreadyResolved_DoesNotRunAgainForTheSameEpisode()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        _provider.Ancestry.Enqueue(UpToDate());
        RebaseStep sut = BuildSut();
        await sut.RunAsync(repository, _provider, null, Now, TestContext.Current.CancellationToken);

        // Act
        await sut.RunAsync(repository, _provider, null, Now.AddMinutes(1), TestContext.Current.CancellationToken);

        // Assert
        SingleResolved();
        _provider.AncestryCalls.Count.ShouldBe(1);
    }

    [Fact]
    public async Task WhenIssueReEntersRebasePending_StartsANewEpisode()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        _provider.Ancestry.Enqueue(UpToDate());
        await BuildSut().RunAsync(repository, _provider, null, Now, TestContext.Current.CancellationToken);
        _provider.Ancestry.Enqueue(UpToDate());

        // Act
        await BuildSut(Pending(enteredAt: EnteredAt.AddHours(1)))
            .RunAsync(repository, _provider, null, Now.AddHours(1), TestContext.Current.CancellationToken);

        // Assert
        _dispatcher.DispatchedEvents.OfType<RebaseResolved>().Count().ShouldBe(2);
    }

    [Fact]
    public async Task WhenPullRequestClosedWithoutMerge_RecordsProviderPullRequestClosed()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        _provider.PullRequestState = Result<PullRequestState>.Ok(new PullRequestState.Closed());

        // Act
        await BuildSut().RunAsync(repository, _provider, null, Now, TestContext.Current.CancellationToken);

        // Assert
        ProviderPullRequestClosed closed = _dispatcher.DispatchedEvents.OfType<ProviderPullRequestClosed>().ShouldHaveSingleItem();
        closed.IssueNumber.ShouldBe(IssueNumber);
        _dispatcher.DispatchedEvents.OfType<RebaseResolved>().ShouldBeEmpty();
        _provider.AncestryCalls.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenIssueClosed_RecordsProviderIssueClosed()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        _provider.IssueClosed = true;

        // Act
        await BuildSut().RunAsync(repository, _provider, null, Now, TestContext.Current.CancellationToken);

        // Assert
        _dispatcher.DispatchedEvents.OfType<ProviderIssueClosed>().ShouldHaveSingleItem().IssueNumber.ShouldBe(IssueNumber);
    }

    [Fact]
    public async Task WhenPullRequestMerged_RecordsNothing()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        _provider.PullRequestState = Result<PullRequestState>.Ok(new PullRequestState.Merged());

        // Act
        await BuildSut().RunAsync(repository, _provider, null, Now, TestContext.Current.CancellationToken);

        // Assert
        _dispatcher.DispatchedEvents.ShouldBeEmpty();
        _provider.AncestryCalls.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenPullRequestMergedAndIssueStillOpen_StaysIdleAndRequestsNoRebase()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        _provider.PullRequestState = Result<PullRequestState>.Ok(new PullRequestState.Merged());

        // Act
        await BuildSut().RunAsync(repository, _provider, null, Now, TestContext.Current.CancellationToken);

        // Assert
        _rebaser.Requests.ShouldBeEmpty();
        _provider.AncestryCalls.ShouldBeEmpty();
        _dispatcher.DispatchedEvents.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenPullRequestReadFails_BacksOffWithoutReadingAncestry()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        _provider.PullRequestState = Result<PullRequestState>.Fail(PullRequestStateErrors.MissingHead());

        // Act
        await BuildSut().RunAsync(repository, _provider, null, Now, TestContext.Current.CancellationToken);

        // Assert
        _dispatcher.DispatchedEvents.ShouldBeEmpty();
        _provider.AncestryCalls.ShouldBeEmpty();
        LoadProgress().TransientFailures.ShouldBe(1);
    }

    [Fact]
    public async Task WhenNudgedForAnotherIssue_LeavesThisIssueAlone()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();

        // Act
        await BuildSut().RunAsync(repository, _provider, IssueNumber + 1, Now, TestContext.Current.CancellationToken);

        // Assert
        _provider.IsClosedCalls.ShouldBe(0);
        _dispatcher.DispatchedEvents.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenIssueLeftRebasePending_ForgetsItsProgress()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        _provider.Ancestry.Enqueue(UpToDate());
        await BuildSut().RunAsync(repository, _provider, null, Now, TestContext.Current.CancellationToken);

        // Act
        await new RebaseStep(
                new StubIssueQueries([]),
                _dbContext,
                _dispatcher,
                _rebaser,
                _nudgeQueue,
                NullLogger<RebaseStep>.Instance)
            .RunAsync(repository, _provider, null, Now.AddMinutes(1), TestContext.Current.CancellationToken);

        // Assert
        _dbContext.ChangeTracker.Clear();
        _dbContext.Set<PendingRebase>().ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenCheckOnlyAndTheBranchIsUpToDate_ResolvesUpToDateWithoutARebaseRequest()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        _provider.Ancestry.Enqueue(UpToDate());

        // Act
        await BuildSut(Pending(checkOnly: true))
            .RunAsync(repository, _provider, null, Now, TestContext.Current.CancellationToken);

        // Assert
        RebaseResolved resolved = SingleResolved();
        resolved.ShouldSatisfyAllConditions(
            () => resolved.Outcome.ShouldBe("up_to_date"),
            () => resolved.Reason.ShouldBeNull());
        _provider.AncestryCalls.Count.ShouldBe(1);
        _rebaser.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenCheckOnlyAndTheBranchIsBehind_ResolvesSkippedFellBehindWithoutARebaseRequest()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        _provider.Ancestry.Enqueue(Behind());

        // Act
        await BuildSut(Pending(checkOnly: true))
            .RunAsync(repository, _provider, null, Now, TestContext.Current.CancellationToken);

        // Assert
        RebaseResolved resolved = SingleResolved();
        resolved.ShouldSatisfyAllConditions(
            () => resolved.Outcome.ShouldBe("skipped"),
            () => resolved.Reason.ShouldBe(RebaseSkipReasons.FellBehind));
        _provider.AncestryCalls.Count.ShouldBe(1);
        _rebaser.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenCheckOnlyAndTheReadFails_BacksOffAndNudgesLater()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        _provider.Ancestry.Enqueue(Result<bool>.Fail(RunPublishingErrors.Transient("502")));

        // Act
        await BuildSut(Pending(checkOnly: true))
            .RunAsync(repository, _provider, null, Now, TestContext.Current.CancellationToken);

        // Assert
        _dispatcher.DispatchedEvents.OfType<RebaseResolved>().ShouldBeEmpty();
        LoadProgress().TransientFailures.ShouldBe(1);
        _rebaser.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenCheckOnlyAndRebaseAfterRunIsOff_ResolvesDisabledWithoutProviderCalls()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository(rebaseAfterRun: false);

        // Act
        await BuildSut(Pending(checkOnly: true))
            .RunAsync(repository, _provider, null, Now, TestContext.Current.CancellationToken);

        // Assert
        SingleResolved().Outcome.ShouldBe("disabled");
        _provider.AncestryCalls.ShouldBeEmpty();
    }

    private sealed class StubIssueQueries(
        IReadOnlyList<RebasePendingIssueInfo> rebasePendingIssues) : IIssueQueries
    {
        public Task<IReadOnlyList<AwaitingInputIssueInfo>> GetAwaitingInputIssuesAsync(MonitoredRepositoryId repositoryId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<AwaitingInputIssueInfo>>([]);

        public Task<IReadOnlySet<int>> GetKnownIssueNumbersAsync(
            MonitoredRepositoryId repositoryId,
            CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlySet<int>>(new HashSet<int>());

        public Task<IReadOnlyDictionary<int, IssueSnapshot>> GetIssueSnapshotsAsync(
            MonitoredRepositoryId repositoryId,
            IReadOnlySet<int> issueNumbers,
            CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyDictionary<int, IssueSnapshot>>(new Dictionary<int, IssueSnapshot>());

        public Task<IReadOnlyList<DependencyEdge>> GetDependencyGraphAsync(
            MonitoredRepositoryId repositoryId,
            CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<DependencyEdge>>([]);

        public Task<IReadOnlyList<ReviewStepIssueInfo>> GetReviewStepIssuesAsync(MonitoredRepositoryId repositoryId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ReviewStepIssueInfo>>([]);


        public Task<IReadOnlyList<QueuedRevisionIssueInfo>> GetQueuedRevisionIssuesAsync(MonitoredRepositoryId repositoryId, CancellationToken cancellationToken) =>

            Task.FromResult<IReadOnlyList<QueuedRevisionIssueInfo>>([]);

        public Task<IReadOnlyList<MarkReadyPendingIssueInfo>> GetMarkReadyPendingIssuesAsync(
            MonitoredRepositoryId repositoryId,
            CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<MarkReadyPendingIssueInfo>>([]);

        public Task<IReadOnlyList<ReviewIssueInfo>> GetReviewIssuesAsync(
            MonitoredRepositoryId repositoryId,
            CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<ReviewIssueInfo>>([]);

        public Task<IReadOnlyList<MergePendingIssueInfo>> GetMergePendingIssuesAsync(
            MonitoredRepositoryId repositoryId,
            CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<MergePendingIssueInfo>>([]);

        public Task<IReadOnlyList<MergeQueueIssueInfo>> GetMergeQueueIssuesAsync(
            MonitoredRepositoryId repositoryId,
            CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<MergeQueueIssueInfo>>([]);

        public Task<IReadOnlyList<RebasePendingIssueInfo>> GetRebasePendingIssuesAsync(
            MonitoredRepositoryId repositoryId,
            CancellationToken cancellationToken)
            => Task.FromResult(rebasePendingIssues);

        public Task<IReadOnlyList<ChecksPendingIssueInfo>> GetChecksPendingIssuesAsync(
            MonitoredRepositoryId repositoryId,
            CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<ChecksPendingIssueInfo>>([]);

        public Task<IReadOnlySet<int>> GetUnpublishedRunIssueNumbersAsync(MonitoredRepositoryId repositoryId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlySet<int>>(new HashSet<int>());

        public Task<IReadOnlySet<int>> GetUntrackableIssueNumbersAsync(
            MonitoredRepositoryId repositoryId,
            CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlySet<int>>(new HashSet<int>());

        public Task<IReadOnlySet<int>> GetDispatchCandidateIssueNumbersAsync(
            MonitoredRepositoryId repositoryId,
            CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlySet<int>>(new HashSet<int>());

        public Task<IReadOnlyList<IssueSummary>> GetIssueSummariesAsync(
            MonitoredRepositoryId? repositoryId,
            CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<IssueSummary>>([]);

        public Task<IssueSummary?> GetIssueSummaryAsync(
            IssueId issueId,
            CancellationToken cancellationToken)
            => Task.FromResult<IssueSummary?>(null);

        public Task<Result<IssueDetail>> GetIssueDetailAsync(
            IssueId issueId,
            CancellationToken cancellationToken)
            => Task.FromResult(Result<IssueDetail>.Fail(IssueErrors.NotFound(issueId)));

        public Task<IReadOnlyList<IssueSummary>> GetActiveIssueSummariesAsync(
            MonitoredRepositoryId? repositoryId,
            IReadOnlyCollection<string>? states,
            CancellationToken cancellationToken)
            => throw new NotImplementedException();

        public Task<PagedIssues> GetResolvedIssueSummariesAsync(
            MonitoredRepositoryId? repositoryId,
            IReadOnlyCollection<string> states,
            string? cursor,
            int limit,
            CancellationToken cancellationToken)
            => throw new NotImplementedException();

        public Task<IssueStateCounts> GetIssueStateCountsAsync(
            MonitoredRepositoryId? repositoryId,
            CancellationToken cancellationToken)
            => throw new NotImplementedException();
    }

    private sealed class RecordingBranchRebaser : IBranchRebaser
    {
        public List<(MonitoredRepositoryId RepositoryId, int IssueNumber, DateTimeOffset EnteredAt, string Branch)> Requests { get; } = [];

        public Task RequestAsync(
            MonitoredRepositoryId repositoryId,
            int issueNumber,
            DateTimeOffset enteredRebasePendingAt,
            string branchName,
            CancellationToken cancellationToken)
        {
            Requests.Add((repositoryId, issueNumber, enteredRebasePendingAt, branchName));
            return Task.CompletedTask;
        }

        public Task RequestCheckAsync(
            MonitoredRepositoryId repositoryId,
            int issueNumber,
            string branchName,
            string checkKey,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException("The rebase step never asks for a conflict check.");
    }

    private sealed class ScriptedProvider : IIssueProvider
    {
        public Queue<Result<bool>> Ancestry { get; } = new();

        public List<(string AncestorRef, string BranchName)> AncestryCalls { get; } = [];

        public int IsClosedCalls { get; private set; }

        public bool IssueClosed { get; set; }

        public Result<PullRequestState> PullRequestState { get; set; } =
            Result<PullRequestState>.Ok(new PullRequestState.Open(CommitSha.From(OldHead), IsDraft: false));

        public Exception? ThrowOnAncestry { get; set; }

        public Task<Result<bool>> IsAncestorAsync(
            RepositorySlug slug,
            string ancestorRef,
            string branchName,
            CancellationToken cancellationToken)
        {
            AncestryCalls.Add((ancestorRef, branchName));
            if (ThrowOnAncestry is { } exception)
            {
                throw exception;
            }

            return Task.FromResult(Ancestry.Dequeue());
        }

        public Task<Result<bool>> IsIssueClosedAsync(
            RepositorySlug slug,
            int issueNumber,
            CancellationToken cancellationToken)
        {
            IsClosedCalls++;
            return Task.FromResult(Result<bool>.Ok(IssueClosed));
        }

        public Task<Result<PullRequestState>> GetPullRequestStateAsync(
            RepositorySlug slug,
            string pullRequestUrl,
            CancellationToken cancellationToken)
            => Task.FromResult(PullRequestState);

        public Task<Result<IssueListing>> GetIssuesAsync(RepositorySlug slug, CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public Task<Result<IReadOnlyList<int>>> GetDependenciesAsync(
            RepositorySlug slug,
            int issueNumber,
            CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public Task<Result<ReviewFeedback>> GetReviewFeedbackAsync(
            RepositorySlug slug,
            string pullRequestUrl,
            DateTimeOffset since,
            PostedCommentIds postedComments,
            CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public Task<Result<BranchProtection>> GetBranchProtectionAsync(RepositorySlug slug, CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public Task<Result> ApplyBranchRulesAsync(RepositorySlug slug, CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public Task<Result<bool>> CreateBranchAsync(RepositorySlug slug, string branchName, CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public Task<Result<bool>> DeleteBranchAsync(RepositorySlug slug, string branchName, CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public Task<Result<MergeRequestByBranch>> GetMergeRequestByBranchAsync(
            RepositorySlug slug,
            string branchName,
            CommitSha? publishedHead,
            CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public Task<Result<BranchCommitSummary>> GetBranchCommitSummaryAsync(
            RepositorySlug slug,
            string branchName,
            CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public Task<Result<bool>> CanPushAsync(RepositorySlug slug, CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public Task<Result<Checks>> GetChecksAsync(RepositorySlug slug, string pullRequestUrl, CancellationToken cancellationToken)
            => throw new NotSupportedException();
    }
}
