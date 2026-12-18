using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Events;
using Foundry.Modules.Issues.Features;
using Foundry.Modules.Issues.Features.StateChanges;
using Foundry.Modules.Issues.Features.WorkerReactions;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Features.StateChanges.IssueStateChangedHandlerTests;

public sealed class HandleAsync
{
    private readonly StubIssueQueries _issueQueries;
    private readonly StubIssueBroadcaster _broadcaster;
    private readonly IssueStateChangedHandler _sut;

    public HandleAsync()
    {
        _issueQueries = new StubIssueQueries();
        _broadcaster = new StubIssueBroadcaster();
        _sut = new IssueStateChangedHandler(_issueQueries, _broadcaster);
    }

    [Fact]
    public async Task WhenIssueStateChanged_QueriesSummaryByIssueId()
    {
        // Arrange
        IssueId issueId = IssueId.New();
        IssueSummary expectedSummary = new(
            Id: issueId.Value,
            IssueNumber: 1,
            Title: "Test Issue",
            State: "queued",
            RepositorySlug: "owner/repo",
            DetectedAt: DateTimeOffset.UtcNow,
            Url: "https://github.com/owner/repo/issues/1",
            FailureClassification: null,
            RepositoryEligibilityStatus: null,
            RunStats: null,
            Stage: "implement",
            NeedsAction: false,
            AwaitsDispatch: true,
            RepositoryId: Guid.NewGuid(),
            WaitsOnBlockers: false,
            EnteredStateAt: DateTimeOffset.UtcNow);
        _issueQueries.SetSummary(issueId, expectedSummary);

        IssueQueued @event = new(issueId, MonitoredRepositoryId.New());

        // Act
        await _sut.HandleAsync(@event, CancellationToken.None);

        // Assert
        _issueQueries.QueriedIssueId.ShouldBe(issueId);
    }

    [Fact]
    public async Task WhenIssueStateChanged_BroadcastsIssueSummary()
    {
        // Arrange
        IssueId issueId = IssueId.New();
        IssueSummary expectedSummary = new(
            Id: issueId.Value,
            IssueNumber: 1,
            Title: "Test Issue",
            State: "queued",
            RepositorySlug: "owner/repo",
            DetectedAt: DateTimeOffset.UtcNow,
            Url: "https://github.com/owner/repo/issues/1",
            FailureClassification: null,
            RepositoryEligibilityStatus: null,
            RunStats: null,
            Stage: "implement",
            NeedsAction: false,
            AwaitsDispatch: true,
            RepositoryId: Guid.NewGuid(),
            WaitsOnBlockers: false,
            EnteredStateAt: DateTimeOffset.UtcNow);
        _issueQueries.SetSummary(issueId, expectedSummary);

        IssueQueued @event = new(issueId, MonitoredRepositoryId.New());

        // Act
        await _sut.HandleAsync(@event, CancellationToken.None);

        // Assert
        _broadcaster.BroadcastedSummary.ShouldBe(expectedSummary);
    }

    [Fact]
    public async Task WhenPublishPhaseChanged_BroadcastsIssueSummary()
    {
        // Arrange
        IssueId issueId = IssueId.New();
        IssueSummary expectedSummary = new(
            Id: issueId.Value,
            IssueNumber: 1,
            Title: "Test Issue",
            State: "in_progress",
            RepositorySlug: "owner/repo",
            DetectedAt: DateTimeOffset.UtcNow,
            Url: "https://github.com/owner/repo/issues/1",
            FailureClassification: null,
            RepositoryEligibilityStatus: null,
            RunStats: null,
            Stage: "implement",
            NeedsAction: false,
            AwaitsDispatch: false,
            RepositoryId: Guid.NewGuid(),
            WaitsOnBlockers: false,
            EnteredStateAt: DateTimeOffset.UtcNow,
            PublishPhase: "publishing");
        _issueQueries.SetSummary(issueId, expectedSummary);
        IIntegrationEventHandler<WorkerRunPublishPhaseChanged> handler = new WorkerRunPublishPhaseChangedHandler(_sut);

        // Act
        await handler.HandleAsync(
            new WorkerRunPublishPhaseChanged(WorkerRunId.New(), issueId.Value, WorkerRunPublishPhase.Publishing),
            CancellationToken.None);

        // Assert
        _broadcaster.BroadcastedSummary.ShouldBe(expectedSummary);
    }

    [Fact]
    public async Task WhenIssueNotFound_DoesNotBroadcast()
    {
        // Arrange
        IssueQueued @event = new(IssueId.New(), MonitoredRepositoryId.New());

        // Act
        await _sut.HandleAsync(@event, CancellationToken.None);

        // Assert
        _broadcaster.BroadcastedSummary.ShouldBeNull();
    }

    private sealed class StubIssueBroadcaster : IIssueBroadcaster
    {
        public IssueSummary? BroadcastedSummary { get; private set; }

        public Task BroadcastAsync(IssueSummary summary, CancellationToken cancellationToken)
        {
            BroadcastedSummary = summary;
            return Task.CompletedTask;
        }
    }

    private sealed class StubIssueQueries : IIssueQueries
    {
        public Task<IReadOnlyList<AwaitingInputIssueInfo>> GetAwaitingInputIssuesAsync(MonitoredRepositoryId repositoryId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<AwaitingInputIssueInfo>>([]);

        private readonly Dictionary<IssueId, IssueSummary> _summaries = [];

        public IssueId? QueriedIssueId { get; private set; }

        public void SetSummary(IssueId issueId, IssueSummary summary) => _summaries[issueId] = summary;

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
            => Task.FromResult<IReadOnlyList<RebasePendingIssueInfo>>([]);

        public Task<IReadOnlyList<ChecksPendingIssueInfo>> GetChecksPendingIssuesAsync(
            MonitoredRepositoryId repositoryId,
            CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<ChecksPendingIssueInfo>>([]);

        public Task<IReadOnlyList<IssueSummary>> GetIssueSummariesAsync(
            MonitoredRepositoryId? repositoryId,
            CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<IssueSummary>>([]);

        public Task<IssueSummary?> GetIssueSummaryAsync(IssueId issueId, CancellationToken cancellationToken)
        {
            QueriedIssueId = issueId;
            _summaries.TryGetValue(issueId, out IssueSummary? summary);
            return Task.FromResult(summary);
        }

        public Task<Result<IssueDetail>> GetIssueDetailAsync(IssueId issueId, CancellationToken cancellationToken)
            => Task.FromResult(Result<IssueDetail>.Fail(IssueErrors.NotFound(issueId)));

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
}
