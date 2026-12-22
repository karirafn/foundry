using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.Events;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Issues.Features;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Features.RetryIssueHandlerTests;

public sealed class HandleAsync : IAsyncDisposable
{
    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;
    private readonly CapturingDomainEventDispatcher _dispatcher;
    private readonly StubIssueQueries _issueQueries;
    private readonly RetryIssue.Handler _sut;

    public HandleAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        DbContextOptions<FoundryDbContext> options = new DbContextOptionsBuilder<FoundryDbContext>()
            .UseSqlite(_connection)
            .Options;

        _dbContext = new FoundryDbContext(options);
        _dbContext.Database.EnsureCreated();
        _dispatcher = new CapturingDomainEventDispatcher();
        _issueQueries = new StubIssueQueries();
        _sut = new RetryIssue.Handler(_dbContext, _dispatcher, TimeProvider.System, _issueQueries);
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _dbContext.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private async Task<FailedIssue> SeedFailedIssueAsync(
        MonitoredRepositoryId repositoryId,
        CancellationToken cancellationToken = default)
    {
        FailedIssue failed = new IssueBuilder()
            .WithMonitoredRepositoryId(repositoryId)
            .WithIssueNumber(1)
            .Failed();
        _dbContext.Set<Issue>().Add(failed);
        await _dbContext.SaveChangesAsync(cancellationToken);
        _dbContext.ChangeTracker.Clear();
        return failed;
    }

    private async Task<ContinuableFailedIssue> SeedContinuableFailedIssueAsync(
        MonitoredRepositoryId repositoryId,
        CancellationToken cancellationToken = default)
    {
        ContinuableFailedIssue failed = new IssueBuilder()
            .WithMonitoredRepositoryId(repositoryId)
            .WithIssueNumber(2)
            .WithBranchName("feat/2-issue-2")
            .ContinuableFailed();
        _dbContext.Set<Issue>().Add(failed);
        await _dbContext.SaveChangesAsync(cancellationToken);
        _dbContext.ChangeTracker.Clear();
        return failed;
    }

    private async Task<RevisionFailedIssue> SeedRevisionFailedIssueAsync(
        MonitoredRepositoryId repositoryId,
        CancellationToken cancellationToken = default)
    {
        RevisionFailedIssue revisionFailed = new IssueBuilder()
            .WithMonitoredRepositoryId(repositoryId)
            .WithIssueNumber(3)
            .RevisionFailed();
        _dbContext.Set<Issue>().Add(revisionFailed);
        await _dbContext.SaveChangesAsync(cancellationToken);
        _dbContext.ChangeTracker.Clear();
        return revisionFailed;
    }

    private async Task<UnchangedIssue> SeedUnchangedIssueAsync(
        MonitoredRepositoryId repositoryId,
        CancellationToken cancellationToken = default)
    {
        UnchangedIssue unchanged = new IssueBuilder()
            .WithMonitoredRepositoryId(repositoryId)
            .WithIssueNumber(5)
            .Unchanged();
        _dbContext.Set<Issue>().Add(unchanged);
        await _dbContext.SaveChangesAsync(cancellationToken);
        _dbContext.ChangeTracker.Clear();
        return unchanged;
    }

    private async Task<FreshQueuedIssue> SeedQueuedIssueAsync(
        MonitoredRepositoryId repositoryId,
        CancellationToken cancellationToken = default)
    {
        FreshQueuedIssue queued = new IssueBuilder()
            .WithMonitoredRepositoryId(repositoryId)
            .WithIssueNumber(4)
            .FreshQueued();
        _dbContext.Set<Issue>().Add(queued);
        await _dbContext.SaveChangesAsync(cancellationToken);
        _dbContext.ChangeTracker.Clear();
        return queued;
    }

    [Fact]
    public async Task WhenFailedIssue_TransitionsToQueuedIssue()
    {
        // Arrange
        FailedIssue failed = await SeedFailedIssueAsync(
            MonitoredRepositoryId.New(),
            TestContext.Current.CancellationToken);
        RetryIssue.Command command = new(failed.Id);

        // Act
        Result<IssueDetail> result = await _sut.HandleAsync(command, CancellationToken.None);

        // Assert
        result.ShouldBeOfType<Result<IssueDetail>.Success>();
        _dbContext.ChangeTracker.Clear();
        Issue? issue = await _dbContext.Set<Issue>()
            .FirstOrDefaultAsync(
                i => i.Id == failed.Id,
                TestContext.Current.CancellationToken);
        issue.ShouldBeOfType<FreshQueuedIssue>();
        result.ShouldBeOfType<Result<IssueDetail>.Success>().Value.Id.ShouldBe(failed.Id.Value);
    }

    [Fact]
    public async Task WhenFailedIssue_DispatchesIssueQueuedEvent()
    {
        // Arrange
        FailedIssue failed = await SeedFailedIssueAsync(
            MonitoredRepositoryId.New(),
            TestContext.Current.CancellationToken);
        RetryIssue.Command command = new(failed.Id);

        // Act
        await _sut.HandleAsync(command, CancellationToken.None);

        // Assert
        _dispatcher.DispatchedEvents
            .OfType<IssueQueued>()
            .ShouldHaveSingleItem();
    }

    [Fact]
    public async Task WhenContinuableFailedIssue_TransitionsToContinuationQueuedIssue()
    {
        // Arrange
        ContinuableFailedIssue failed = await SeedContinuableFailedIssueAsync(
            MonitoredRepositoryId.New(),
            TestContext.Current.CancellationToken);
        RetryIssue.Command command = new(failed.Id);

        // Act
        Result<IssueDetail> result = await _sut.HandleAsync(command, CancellationToken.None);

        // Assert
        result.ShouldBeOfType<Result<IssueDetail>.Success>();
        _dbContext.ChangeTracker.Clear();
        Issue? issue = await _dbContext.Set<Issue>()
            .FirstOrDefaultAsync(
                i => i.Id == failed.Id,
                TestContext.Current.CancellationToken);
        issue.ShouldBeOfType<ContinuationQueuedIssue>();
        result.ShouldBeOfType<Result<IssueDetail>.Success>().Value.Id.ShouldBe(failed.Id.Value);
    }

    [Fact]
    public async Task WhenContinuableFailedIssue_DispatchesIssueContinuationQueuedEvent()
    {
        // Arrange
        ContinuableFailedIssue failed = await SeedContinuableFailedIssueAsync(
            MonitoredRepositoryId.New(),
            TestContext.Current.CancellationToken);
        RetryIssue.Command command = new(failed.Id);

        // Act
        await _sut.HandleAsync(command, CancellationToken.None);

        // Assert
        _dispatcher.DispatchedEvents
            .OfType<IssueContinuationQueued>()
            .ShouldHaveSingleItem();
    }

    [Fact]
    public async Task WhenRevisionFailedIssue_TransitionsToRevisionQueuedIssue()
    {
        // Arrange
        RevisionFailedIssue failed = await SeedRevisionFailedIssueAsync(
            MonitoredRepositoryId.New(),
            TestContext.Current.CancellationToken);
        RetryIssue.Command command = new(failed.Id);

        // Act
        Result<IssueDetail> result = await _sut.HandleAsync(command, CancellationToken.None);

        // Assert
        result.ShouldBeOfType<Result<IssueDetail>.Success>();
        _dbContext.ChangeTracker.Clear();
        Issue? issue = await _dbContext.Set<Issue>()
            .FirstOrDefaultAsync(
                i => i.Id == failed.Id,
                TestContext.Current.CancellationToken);
        issue.ShouldBeOfType<RevisionQueuedIssue>();
        result.ShouldBeOfType<Result<IssueDetail>.Success>().Value.Id.ShouldBe(failed.Id.Value);
    }

    [Fact]
    public async Task WhenRevisionFailedIssue_DispatchesIssueRevisionQueuedEvent()
    {
        // Arrange
        RevisionFailedIssue failed = await SeedRevisionFailedIssueAsync(
            MonitoredRepositoryId.New(),
            TestContext.Current.CancellationToken);
        RetryIssue.Command command = new(failed.Id);

        // Act
        await _sut.HandleAsync(command, CancellationToken.None);

        // Assert
        _dispatcher.DispatchedEvents
            .OfType<IssueRevisionQueued>()
            .ShouldHaveSingleItem();
    }

    [Fact]
    public async Task WhenUnchangedIssue_TransitionsToQueuedIssue()
    {
        // Arrange
        UnchangedIssue unchanged = await SeedUnchangedIssueAsync(
            MonitoredRepositoryId.New(),
            TestContext.Current.CancellationToken);
        RetryIssue.Command command = new(unchanged.Id);

        // Act
        Result<IssueDetail> result = await _sut.HandleAsync(command, CancellationToken.None);

        // Assert
        result.ShouldBeOfType<Result<IssueDetail>.Success>();
        _dbContext.ChangeTracker.Clear();
        Issue? issue = await _dbContext.Set<Issue>()
            .FirstOrDefaultAsync(
                i => i.Id == unchanged.Id,
                TestContext.Current.CancellationToken);
        issue.ShouldBeOfType<FreshQueuedIssue>();
        result.ShouldBeOfType<Result<IssueDetail>.Success>().Value.Id.ShouldBe(unchanged.Id.Value);
    }

    [Fact]
    public async Task WhenUnchangedIssue_DispatchesIssueQueuedEvent()
    {
        // Arrange
        UnchangedIssue unchanged = await SeedUnchangedIssueAsync(
            MonitoredRepositoryId.New(),
            TestContext.Current.CancellationToken);
        RetryIssue.Command command = new(unchanged.Id);

        // Act
        await _sut.HandleAsync(command, CancellationToken.None);

        // Assert
        _dispatcher.DispatchedEvents
            .OfType<IssueQueued>()
            .ShouldHaveSingleItem();
    }

    [Fact]
    public async Task WhenBranchDivergedIssue_QueuesAContinuationOnTheIssueBranch()
    {
        // Arrange
        BranchDivergedIssue diverged = new IssueBuilder()
            .WithIssueNumber(5)
            .WithBranchName("feat/5-issue-5")
            .BranchDiverged("feat/5-issue-5-run-abc");
        _dbContext.Set<Issue>().Add(diverged);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        Result<IssueDetail> result = await _sut.HandleAsync(new RetryIssue.Command(diverged.Id), CancellationToken.None);

        // Assert
        result.ShouldBeOfType<Result<IssueDetail>.Success>();
        _dbContext.ChangeTracker.Clear();
        Issue issue = await _dbContext.Set<Issue>()
            .SingleAsync(i => i.Id == diverged.Id, TestContext.Current.CancellationToken);
        issue.ShouldBeOfType<ContinuationQueuedIssue>().BranchName.ShouldBe("feat/5-issue-5");
    }

    [Fact]
    public async Task WhenPublishFailedIssue_ReturnsWrongStateBecauseRetryWouldAbandonTheRun()
    {
        // Arrange
        PublishFailedIssue publishFailed = new IssueBuilder().WithIssueNumber(6).PublishFailed();
        _dbContext.Set<Issue>().Add(publishFailed);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        Result<IssueDetail> result = await _sut.HandleAsync(new RetryIssue.Command(publishFailed.Id), CancellationToken.None);

        // Assert
        result.ShouldBeOfType<Result<IssueDetail>.Failure>().Error.Code.ShouldBe(IssueErrors.WrongStateCode);
    }

    [Fact]
    public async Task WhenIssueInWrongState_ReturnsWrongStateError()
    {
        // Arrange
        FreshQueuedIssue queued = await SeedQueuedIssueAsync(
            MonitoredRepositoryId.New(),
            TestContext.Current.CancellationToken);
        RetryIssue.Command command = new(queued.Id);

        // Act
        Result<IssueDetail> result = await _sut.HandleAsync(command, CancellationToken.None);

        // Assert
        Result<IssueDetail>.Failure failure = result.ShouldBeOfType<Result<IssueDetail>.Failure>();
        failure.Error.Code.ShouldBe(IssueErrors.WrongStateCode);
    }

    [Fact]
    public async Task WhenIssueInWrongState_NoStateChange()
    {
        // Arrange
        FreshQueuedIssue queued = await SeedQueuedIssueAsync(
            MonitoredRepositoryId.New(),
            TestContext.Current.CancellationToken);
        RetryIssue.Command command = new(queued.Id);

        // Act
        await _sut.HandleAsync(command, CancellationToken.None);

        // Assert
        _dbContext.ChangeTracker.Clear();
        Issue? issue = await _dbContext.Set<Issue>()
            .FirstOrDefaultAsync(
                i => i.Id == queued.Id,
                TestContext.Current.CancellationToken);
        issue.ShouldBeOfType<FreshQueuedIssue>();
    }

    [Fact]
    public async Task WhenIssueNotFound_ReturnsNotFoundError()
    {
        // Arrange
        IssueId nonExistentId = IssueId.New();
        RetryIssue.Command command = new(nonExistentId);

        // Act
        Result<IssueDetail> result = await _sut.HandleAsync(command, CancellationToken.None);

        // Assert
        Result<IssueDetail>.Failure failure = result.ShouldBeOfType<Result<IssueDetail>.Failure>();
        failure.Error.Code.ShouldBe(IssueErrors.NotFoundCode);
    }

    private sealed class StubIssueQueries : IIssueQueries
    {
        public Task<IReadOnlyList<AwaitingInputIssueInfo>> GetAwaitingInputIssuesAsync(MonitoredRepositoryId repositoryId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<AwaitingInputIssueInfo>>([]);

        public Task<Result<IssueDetail>> GetIssueDetailAsync(
            IssueId issueId,
            CancellationToken cancellationToken)
        {
            IssueDetail detail = new(
                Id: issueId.Value,
                IssueNumber: 1,
                Title: "stub",
                State: "queued",
                RepositorySlug: "owner/repo",
                DetectedAt: DateTimeOffset.UtcNow,
                Url: "https://github.com/owner/repo/issues/1",
                Author: "octocat",
                Labels: [],
                StateDetails: null,
                Kind: new IssueKindDetails(IssueKindDetails.UnclassifiedSource, null, null),
                Triage: null,
                Clarifications: [],
                RunKind: null,
                ImplementDemand: null,
                DemandReason: null,
                DemandEscalated: false,
                Summary: new IssueSummary(
                    issueId.Value,
                    1,
                    "stub",
                    "queued",
                    "owner/repo",
                    DateTimeOffset.UtcNow,
                    "https://github.com/owner/repo/issues/1",
                    FailureClassification: null,
                    RepositoryEligibilityStatus: null,
                    RunStats: null,
                    Stage: IssueSummary.ImplementStage,
                    NeedsAction: false,
                    AwaitsDispatch: true,
                    RepositoryId: Guid.Empty,
                    WaitsOnBlockers: false,
                    EnteredStateAt: DateTimeOffset.UtcNow),
                RevertedFileOffers: [],
                RevertedFileRestore: null,
                ChecksRun: null);
            return Task.FromResult(Result<IssueDetail>.Ok(detail));
        }

        public Task<IReadOnlySet<int>> GetKnownIssueNumbersAsync(
            MonitoredRepositoryId repositoryId,
            CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlySet<int>>(new HashSet<int>());

        public Task<IReadOnlyDictionary<int, IssueSnapshot>> GetIssueSnapshotsAsync(
            MonitoredRepositoryId repositoryId,
            IReadOnlySet<int> issueNumbers,
            CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyDictionary<int, IssueSnapshot>>(new Dictionary<int, IssueSnapshot>());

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
            => Task.FromResult<IReadOnlyList<RebasePendingIssueInfo>>([]);

        public Task<IReadOnlyList<ChecksPendingIssueInfo>> GetChecksPendingIssuesAsync(
            MonitoredRepositoryId repositoryId,
            CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<ChecksPendingIssueInfo>>([]);

        public Task<IReadOnlyList<IssueSummary>> GetIssueSummariesAsync(
            MonitoredRepositoryId? repositoryId,
            CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<IssueSummary>>([]);

        public Task<IssueSummary?> GetIssueSummaryAsync(
            IssueId issueId,
            CancellationToken cancellationToken)
            => Task.FromResult<IssueSummary?>(null);

        public Task<IReadOnlyList<DependencyEdge>> GetDependencyGraphAsync(
            MonitoredRepositoryId repositoryId,
            CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<DependencyEdge>>([]);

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

    [Fact]
    public async Task WhenAnOperatorRetries_TheTransitionRowRecordsTheOperatorAndNoRun()
    {
        // Arrange
        FailedIssue failed = await SeedFailedIssueAsync(
            MonitoredRepositoryId.New(),
            TestContext.Current.CancellationToken);

        // Act
        await _sut.HandleAsync(new RetryIssue.Command(failed.Id), CancellationToken.None);

        // Assert
        IssueStepTransition row = await TransitionLogReader.LastAsync(_dbContext, failed.Id);
        (row.State, row.Actor, row.WorkerRunId).ShouldBe(("queued", TransitionActor.Operator, (WorkerRunId?)null));
    }
}
