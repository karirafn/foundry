using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Commands;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.MarkReady;
using Foundry.Modules.Monitoring.Features.Providers;
using Foundry.Modules.Monitoring.Features.Providers.Checks;
using Foundry.Modules.Monitoring.Features.Providers.Comments;
using Foundry.Modules.Monitoring.Features.Providers.Feedback;
using Foundry.Modules.Monitoring.Features.Webhooks.Nudges;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Features.MarkReady.MarkReadyStepTests;

/// <summary>
/// Tests for the mark-ready step (ADR 0120): each test drives one path from a mark-ready-pending issue to a
/// <see cref="MarkReadyResolved"/> outcome, a closure event, or a retry.
/// </summary>
public sealed class RunAsync : IAsyncDisposable
{
    private const string PrUrl = "https://github.com/owner/repo/pull/99";
    private const string Head = "1111111111111111111111111111111111111111";
    private const int IssueNumber = 42;

    private static readonly DateTimeOffset EnteredAt = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Now = EnteredAt.AddSeconds(5);

    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;
    private readonly CapturingIntegrationEventDispatcher _dispatcher = new();
    private readonly WebhookNudgeQueue _nudgeQueue = new(NullLogger<WebhookNudgeQueue>.Instance);
    private readonly StubIssueQueries _issueQueries = new();
    private readonly ScriptedProvider _provider = new();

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

    private MonitoredRepository SeedRepository()
    {
        MonitoredRepository repository = MonitoredRepository.Create(
            RepositorySlug.Create("owner/repo").ValueOrThrow(),
            "github.com",
            null).ValueOrThrow();
        _dbContext.Set<MonitoredRepository>().Add(repository);
        _dbContext.SaveChanges();
        return repository;
    }

    private void SetPending(
        int issueNumber = IssueNumber,
        DateTimeOffset? enteredAt = null,
        bool isPullRequestMarkedReady = false) =>
        _issueQueries.MarkReadyPending.Add(
            new MarkReadyPendingIssueInfo(issueNumber, PrUrl, enteredAt ?? EnteredAt, isPullRequestMarkedReady));

    private MarkReadyStep BuildSut() =>
        new(_issueQueries, _dbContext, _dispatcher, _nudgeQueue, NullLogger<MarkReadyStep>.Instance);

    private Task RunStepAsync(MonitoredRepository repository, DateTimeOffset now, int? issueNumber = null) =>
        BuildSut().RunAsync(repository, _provider, issueNumber, now, TestContext.Current.CancellationToken);

    private PendingMarkReady LoadProgress()
    {
        _dbContext.ChangeTracker.Clear();
        return _dbContext.Set<PendingMarkReady>().Single();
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

    private static Result<PullRequestState> Draft() =>
        Result<PullRequestState>.Ok(new PullRequestState.Open(CommitSha.From(Head), IsDraft: true));

    private static Result<PullRequestState> Ready() =>
        Result<PullRequestState>.Ok(new PullRequestState.Open(CommitSha.From(Head), IsDraft: false));

    private static Result Failed() => Result.Fail(RunPublishingErrors.Transient("provider unavailable"));

    [Fact]
    public async Task WhenThePullRequestIsADraft_MarksItReadyAndResolvesMarked()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        SetPending();
        _provider.PullRequestState = Draft();

        // Act
        await RunStepAsync(repository, Now);

        // Assert
        _provider.MarkReadyCalls.ShouldHaveSingleItem().ShouldBe(PrUrl);
        _dispatcher.DispatchedEvents.ShouldHaveSingleItem()
            .ShouldBe(new MarkReadyResolved(repository.Id, IssueNumber, Marked: true));
        LoadProgress().ResolvedAt.ShouldBe(Now);
    }

    [Fact]
    public async Task WhenThePullRequestIsNotADraft_ResolvesMarkedWithoutMarkingIt()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        SetPending();
        _provider.PullRequestState = Ready();

        // Act
        await RunStepAsync(repository, Now);

        // Assert
        _provider.MarkReadyCalls.ShouldBeEmpty();
        _dispatcher.DispatchedEvents.ShouldHaveSingleItem()
            .ShouldBe(new MarkReadyResolved(repository.Id, IssueNumber, Marked: true));
    }

    [Fact]
    public async Task WhenFoundryAlreadyRecordedThePullRequestMarkedReady_ResolvesMarkedWithoutAProviderCall()
    {
        // Arrange — a person re-drafted the pull request after Foundry marked it ready; that stands.
        MonitoredRepository repository = SeedRepository();
        SetPending(isPullRequestMarkedReady: true);
        _provider.PullRequestState = Draft();

        // Act
        await RunStepAsync(repository, Now);

        // Assert
        _provider.ShouldSatisfyAllConditions(
            () => _provider.IssueReads.ShouldBe(0),
            () => _provider.PullRequestReads.ShouldBe(0),
            () => _provider.MarkReadyCalls.ShouldBeEmpty());
        _dispatcher.DispatchedEvents.ShouldHaveSingleItem()
            .ShouldBe(new MarkReadyResolved(repository.Id, IssueNumber, Marked: true));
    }

    [Fact]
    public async Task WhenTheMarkCallFails_RecordsATransientFailureAndNudgesAtTheBackoff()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        SetPending();
        _provider.PullRequestState = Draft();
        _provider.MarkReadyResult = Failed();

        // Act
        await RunStepAsync(repository, Now);

        // Assert
        _dispatcher.DispatchedEvents.ShouldBeEmpty();
        PendingMarkReady progress = LoadProgress();
        progress.ShouldSatisfyAllConditions(
            () => progress.TransientFailures.ShouldBe(1),
            () => progress.NextAttemptAt.ShouldBe(Now.AddSeconds(30)),
            () => progress.IsResolved.ShouldBeFalse());
        DrainNudges().ShouldHaveSingleItem().ShouldBe(
            new Nudge(new NudgeKey(repository.Id, NudgePass.MarkReady, IssueNumber), Now.AddSeconds(30)));
    }

    [Fact]
    public async Task WhenTheDraftReadFails_RecordsATransientFailure()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        SetPending();
        _provider.PullRequestState = Result<PullRequestState>.Fail(RunPublishingErrors.Transient("read failed"));

        // Act
        await RunStepAsync(repository, Now);

        // Assert
        _dispatcher.DispatchedEvents.ShouldBeEmpty();
        _provider.MarkReadyCalls.ShouldBeEmpty();
        LoadProgress().TransientFailures.ShouldBe(1);
    }

    [Fact]
    public async Task WhenTheProviderThrowsAnHttpFailure_RecordsATransientFailure()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        SetPending();
        _provider.PullRequestState = Draft();
        _provider.ThrowOnMarkReady = new HttpRequestException("connection reset");

        // Act
        await RunStepAsync(repository, Now);

        // Assert
        _dispatcher.DispatchedEvents.ShouldBeEmpty();
        LoadProgress().TransientFailures.ShouldBe(1);
    }

    [Fact]
    public async Task WhenNotYetDue_MakesNoProviderCallAndNudgesAtTheNextAttempt()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        SetPending();
        _provider.PullRequestState = Draft();
        _provider.MarkReadyResult = Failed();
        await RunStepAsync(repository, Now);
        DrainNudges();
        int readsBefore = _provider.PullRequestReads;

        // Act
        await RunStepAsync(repository, Now.AddSeconds(29));

        // Assert
        _provider.PullRequestReads.ShouldBe(readsBefore);
        _provider.MarkReadyCalls.Count.ShouldBe(1);
        DrainNudges().ShouldHaveSingleItem().NotBefore.ShouldBe(Now.AddSeconds(30));
    }

    [Fact]
    public async Task WhenProgressSurvivesARestart_KeepsTheBudgetAndBackoff()
    {
        // Arrange — a new step instance over a cleared context reads the persisted record, as a restarted host does.
        MonitoredRepository repository = SeedRepository();
        SetPending();
        _provider.PullRequestState = Draft();
        _provider.MarkReadyResult = Failed();
        await RunStepAsync(repository, Now);
        _dbContext.ChangeTracker.Clear();

        // Act
        await RunStepAsync(repository, Now.AddSeconds(30));

        // Assert
        PendingMarkReady progress = LoadProgress();
        progress.ShouldSatisfyAllConditions(
            () => progress.TransientFailures.ShouldBe(2),
            () => progress.NextAttemptAt.ShouldBe(Now.AddSeconds(30 + 60)));
    }

    [Fact]
    public async Task WhenTheRetryBudgetIsExhausted_ResolvesNotMarked()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        SetPending();
        _provider.PullRequestState = Draft();
        _provider.MarkReadyResult = Failed();
        DateTimeOffset at = Now;
        for (int attempt = 1; attempt < PendingMarkReady.MaxTransientFailures; attempt++)
        {
            await RunStepAsync(repository, at);
            at = LoadProgress().NextAttemptAt!.Value;
        }

        _dispatcher.DispatchedEvents.ShouldBeEmpty();

        // Act
        await RunStepAsync(repository, at);

        // Assert
        _provider.MarkReadyCalls.Count.ShouldBe(PendingMarkReady.MaxTransientFailures);
        _dispatcher.DispatchedEvents.ShouldHaveSingleItem()
            .ShouldBe(new MarkReadyResolved(repository.Id, IssueNumber, Marked: false));
        LoadProgress().ResolvedAt.ShouldBe(at);
    }

    [Fact]
    public async Task WhenTheIssueIsClosed_RaisesProviderIssueClosedAndNoResolution()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        SetPending();
        _provider.IssueClosed = true;
        _provider.PullRequestState = Result<PullRequestState>.Ok(new PullRequestState.Merged());

        // Act
        await RunStepAsync(repository, Now);

        // Assert
        _dispatcher.DispatchedEvents.ShouldHaveSingleItem()
            .ShouldBe(new ProviderIssueClosed(repository.Id, IssueNumber, PullRequestMerged: true));
        _provider.MarkReadyCalls.ShouldBeEmpty();
        LoadProgress().IsResolved.ShouldBeTrue();
    }

    [Fact]
    public async Task WhenThePullRequestIsClosedWithoutMerge_RaisesProviderPullRequestClosedAndNoResolution()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        SetPending();
        _provider.PullRequestState = Result<PullRequestState>.Ok(new PullRequestState.Closed());

        // Act
        await RunStepAsync(repository, Now);

        // Assert
        _dispatcher.DispatchedEvents.ShouldHaveSingleItem()
            .ShouldBe(new ProviderPullRequestClosed(repository.Id, IssueNumber));
        _provider.MarkReadyCalls.ShouldBeEmpty();
        LoadProgress().IsResolved.ShouldBeTrue();
    }

    [Fact]
    public async Task WhenThePullRequestMergedWhileTheIssueIsOpen_RaisesNothingAndStaysUnresolved()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        SetPending();
        _provider.PullRequestState = Result<PullRequestState>.Ok(new PullRequestState.Merged());

        // Act
        await RunStepAsync(repository, Now);

        // Assert
        _dispatcher.DispatchedEvents.ShouldBeEmpty();
        _provider.MarkReadyCalls.ShouldBeEmpty();
        PendingMarkReady progress = LoadProgress();
        progress.ShouldSatisfyAllConditions(
            () => progress.IsResolved.ShouldBeFalse(),
            () => progress.TransientFailures.ShouldBe(0));
    }

    [Fact]
    public async Task WhenTheEpisodeIsAlreadyResolved_MakesNoProviderCallAndRaisesNothing()
    {
        // Arrange — the issue still reads mark-ready-pending until the outbox delivers the resolution.
        MonitoredRepository repository = SeedRepository();
        SetPending();
        _provider.PullRequestState = Draft();
        await RunStepAsync(repository, Now);
        int readsBefore = _provider.PullRequestReads;
        int eventsBefore = _dispatcher.DispatchedEvents.Count;

        // Act
        await RunStepAsync(repository, Now.AddSeconds(1));

        // Assert
        _provider.PullRequestReads.ShouldBe(readsBefore);
        _provider.MarkReadyCalls.Count.ShouldBe(1);
        _dispatcher.DispatchedEvents.Count.ShouldBe(eventsBefore);
    }

    [Fact]
    public async Task WhenTheIssueReEntersMarkReadyPending_StartsAFreshEpisode()
    {
        // Arrange — the first episode exhausted its budget and failed open.
        MonitoredRepository repository = SeedRepository();
        SetPending();
        _provider.PullRequestState = Draft();
        _provider.MarkReadyResult = Failed();
        DateTimeOffset at = Now;
        for (int attempt = 0; attempt < PendingMarkReady.MaxTransientFailures; attempt++)
        {
            await RunStepAsync(repository, at);
            at = LoadProgress().NextAttemptAt ?? at;
        }

        DateTimeOffset reEnteredAt = at.AddMinutes(5);
        _issueQueries.MarkReadyPending.Clear();
        SetPending(enteredAt: reEnteredAt);
        _provider.MarkReadyResult = Result.Ok();
        int eventsBefore = _dispatcher.DispatchedEvents.Count;

        // Act
        await RunStepAsync(repository, reEnteredAt.AddSeconds(1));

        // Assert
        _dispatcher.DispatchedEvents.Skip(eventsBefore).ShouldHaveSingleItem()
            .ShouldBe(new MarkReadyResolved(repository.Id, IssueNumber, Marked: true));
        PendingMarkReady progress = LoadProgress();
        progress.ShouldSatisfyAllConditions(
            () => progress.EnteredMarkReadyPendingAt.ShouldBe(reEnteredAt),
            () => progress.TransientFailures.ShouldBe(0),
            () => progress.ResolvedAt.ShouldBe(reEnteredAt.AddSeconds(1)));
    }

    [Fact]
    public async Task WhenNudgedForOneIssue_RunsOnlyThatIssue()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        SetPending(issueNumber: 7);
        SetPending(issueNumber: IssueNumber);
        _provider.PullRequestState = Ready();

        // Act
        await RunStepAsync(repository, Now, issueNumber: IssueNumber);

        // Assert
        _dispatcher.DispatchedEvents.ShouldHaveSingleItem()
            .ShouldBe(new MarkReadyResolved(repository.Id, IssueNumber, Marked: true));
    }

    [Fact]
    public async Task WhenAnIssueLeftMarkReadyPending_TheScheduledPassForgetsItsProgress()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        SetPending();
        _provider.PullRequestState = Ready();
        await RunStepAsync(repository, Now);
        _issueQueries.MarkReadyPending.Clear();

        // Act
        await RunStepAsync(repository, Now.AddSeconds(1));

        // Assert
        _dbContext.ChangeTracker.Clear();
        _dbContext.Set<PendingMarkReady>().ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenAnIssueLeftMarkReadyPending_ANudgedPassKeepsItsProgress()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        SetPending();
        _provider.PullRequestState = Ready();
        await RunStepAsync(repository, Now);
        _issueQueries.MarkReadyPending.Clear();

        // Act
        await RunStepAsync(repository, Now.AddSeconds(1), issueNumber: 7);

        // Assert
        LoadProgress().IssueNumber.ShouldBe(IssueNumber);
    }

    private sealed class StubIssueQueries : IIssueQueries
    {
        public List<MarkReadyPendingIssueInfo> MarkReadyPending { get; } = [];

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
            => Task.FromResult<IReadOnlyList<MarkReadyPendingIssueInfo>>([.. MarkReadyPending]);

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
            => Task.FromResult<IReadOnlyList<RebasePendingIssueInfo>>([]);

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
    private sealed class ScriptedProvider : IIssueProvider
    {
        public bool IssueClosed { get; set; }

        public Result<PullRequestState> PullRequestState { get; set; } = Ready();

        public Result MarkReadyResult { get; set; } = Result.Ok();

        public Exception? ThrowOnMarkReady { get; set; }

        public int IssueReads { get; private set; }

        public int PullRequestReads { get; private set; }

        public List<string> MarkReadyCalls { get; } = [];

        public Task<Result<bool>> IsIssueClosedAsync(
            RepositorySlug slug,
            int issueNumber,
            CancellationToken cancellationToken)
        {
            IssueReads++;
            return Task.FromResult(Result<bool>.Ok(IssueClosed));
        }

        public Task<Result<PullRequestState>> GetPullRequestStateAsync(
            RepositorySlug slug,
            string pullRequestUrl,
            CancellationToken cancellationToken)
        {
            PullRequestReads++;
            return Task.FromResult(PullRequestState);
        }

        public Task<Result> MarkPullRequestReadyAsync(
            RepositorySlug slug,
            string pullRequestUrl,
            CancellationToken cancellationToken)
        {
            MarkReadyCalls.Add(pullRequestUrl);
            if (ThrowOnMarkReady is { } exception)
            {
                throw exception;
            }

            return Task.FromResult(MarkReadyResult);
        }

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
