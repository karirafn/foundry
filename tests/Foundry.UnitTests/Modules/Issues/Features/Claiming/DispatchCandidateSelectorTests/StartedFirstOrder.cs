using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Features.Claiming;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Features.Claiming.DispatchCandidateSelectorTests;

/// <summary>
/// Started work, waiting post-mortems included, takes a free slot first in start order (ADR 0141).
/// </summary>
public sealed class StartedFirstOrder : IAsyncDisposable
{
    private static readonly DateTimeOffset Earlier = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Later = Earlier.AddHours(1);

    private static readonly RepositoryDispatchInfo DispatchInfo = new(
        "owner/repo",
        new Uri("https://github.com/owner/repo.git"),
        "GITHUB_PAT",
        new WorkerProvider.GitHub(),
        "https://api.github.com/repos/owner/repo/issues",
        "github.com");

    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;
    private readonly StubPendingPostmortemQueries _pendingPostmortems = new();
    private readonly MonitoredRepositoryId _repositoryId = MonitoredRepositoryId.New();

    public StartedFirstOrder()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();
        _dbContext = new FoundryDbContext(new DbContextOptionsBuilder<FoundryDbContext>().UseSqlite(_connection).Options);
        _dbContext.Database.EnsureCreated();
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _dbContext.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task WhenAStartedIssueAndAnUnstartedTriageWait_ClaimsTheStartedIssue()
    {
        // Arrange
        FreshQueuedIssue started = Seed(NewIssue().WithIssueNumber(9).WithTransitionedAt(Earlier).FreshQueued());
        Seed(NewIssue().WithIssueNumber(1).TriageQueued());

        // Act
        SelectionOutcome outcome = await BuildSelector().SelectAsync(TestContext.Current.CancellationToken);

        // Assert
        outcome.ShouldBeOfType<SelectionOutcome.Selected>().Candidate.Issue.Id.ShouldBe(started.Id);
    }

    [Fact]
    public async Task WhenTwoStartedIssuesWait_ClaimsTheEarlierStartedWhateverItsRunKind()
    {
        // Arrange — the earlier-started issue is fresh work, the later one a revision
        FreshQueuedIssue earlierFresh = Seed(NewIssue().WithIssueNumber(9).WithTransitionedAt(Earlier).FreshQueued());
        Seed(NewIssue()
            .WithIssueNumber(1)
            .WithTransitionedAt(Later)
            .WithReviewComments([new ReviewComment("Please fix the formatting.")])
            .RevisionQueued());

        // Act
        SelectionOutcome outcome = await BuildSelector().SelectAsync(TestContext.Current.CancellationToken);

        // Assert
        outcome.ShouldBeOfType<SelectionOutcome.Selected>().Candidate.Issue.Id.ShouldBe(earlierFresh.Id);
    }

    [Fact]
    public async Task WhenAPostmortemsIssueStartedFirst_GrantsThePostmortemBeforeAnyIssueClaim()
    {
        // Arrange
        CompletedIssue finished = Seed(NewIssue().WithIssueNumber(30).WithTransitionedAt(Earlier).Completed());
        _pendingPostmortems.Wait(finished.Id.Value, Later.AddDays(1));
        Seed(NewIssue().WithIssueNumber(2).WithTransitionedAt(Later).FreshQueued());

        // Act
        SelectionOutcome outcome = await BuildSelector().SelectAsync(TestContext.Current.CancellationToken);

        // Assert
        outcome.ShouldBeOfType<SelectionOutcome.PostmortemGranted>().IssueId.ShouldBe(finished.Id);
    }

    [Fact]
    public async Task WhenAnIssueStartedBeforeThePostmortemsIssue_ClaimsTheIssue()
    {
        // Arrange
        CompletedIssue finished = Seed(NewIssue().WithIssueNumber(30).WithTransitionedAt(Later).Completed());
        _pendingPostmortems.Wait(finished.Id.Value, Later.AddDays(1));
        FreshQueuedIssue earlier = Seed(NewIssue().WithIssueNumber(2).WithTransitionedAt(Earlier).FreshQueued());

        // Act
        SelectionOutcome outcome = await BuildSelector().SelectAsync(TestContext.Current.CancellationToken);

        // Assert
        outcome.ShouldBeOfType<SelectionOutcome.Selected>().Candidate.Issue.Id.ShouldBe(earlier.Id);
    }

    [Fact]
    public async Task WhenOnlyAPostmortemWaits_GrantsIt()
    {
        // Arrange
        CompletedIssue finished = Seed(NewIssue().WithTransitionedAt(Earlier).Completed());
        _pendingPostmortems.Wait(finished.Id.Value, Later);

        // Act
        SelectionOutcome outcome = await BuildSelector().SelectAsync(TestContext.Current.CancellationToken);

        // Assert
        outcome.ShouldBeOfType<SelectionOutcome.PostmortemGranted>().IssueId.ShouldBe(finished.Id);
    }

    [Fact]
    public async Task WhenThePostmortemsRepositoryIsAtItsLimit_ClaimsTheNextCandidateInAnotherRepository()
    {
        // Arrange — the post-mortem's repository already runs its one allowed worker
        MonitoredRepositoryId otherRepositoryId = MonitoredRepositoryId.New();
        CompletedIssue finished = Seed(NewIssue().WithIssueNumber(30).WithTransitionedAt(Earlier).Completed());
        _pendingPostmortems.Wait(finished.Id.Value, Later);
        Seed(NewIssue().WithIssueNumber(31).InProgress());
        FreshQueuedIssue other = Seed(NewIssue()
            .WithMonitoredRepositoryId(otherRepositoryId)
            .WithIssueNumber(2)
            .WithTransitionedAt(Later)
            .FreshQueued());

        // Act
        SelectionOutcome outcome = await BuildSelector(eligible:
            [
                new EligibleRepository(_repositoryId.Value, Position: 0, MaxConcurrentWorkers: 1, Host: "github.com"),
                new EligibleRepository(otherRepositoryId.Value, Position: 1, MaxConcurrentWorkers: 1, Host: "github.com"),
            ])
            .SelectAsync(TestContext.Current.CancellationToken);

        // Assert
        outcome.ShouldBeOfType<SelectionOutcome.Selected>().Candidate.Issue.Id.ShouldBe(other.Id);
    }

    [Fact]
    public async Task WhenThePostmortemsRepositoryIsNotEligible_ClaimsTheIssueAndKeepsThePostmortemWaiting()
    {
        // Arrange
        MonitoredRepositoryId ineligibleRepositoryId = MonitoredRepositoryId.New();
        CompletedIssue finished = Seed(NewIssue()
            .WithMonitoredRepositoryId(ineligibleRepositoryId)
            .WithTransitionedAt(Earlier)
            .Completed());
        _pendingPostmortems.Wait(finished.Id.Value, Later);
        FreshQueuedIssue queued = Seed(NewIssue().WithIssueNumber(2).WithTransitionedAt(Later).FreshQueued());

        // Act
        SelectionOutcome outcome = await BuildSelector().SelectAsync(TestContext.Current.CancellationToken);

        // Assert
        outcome.ShouldBeOfType<SelectionOutcome.Selected>().Candidate.Issue.Id.ShouldBe(queued.Id);
    }

    [Fact]
    public async Task WhenThePostmortemsRepositoryIsOnAPausedHost_ReturnsNoCandidates()
    {
        // Arrange
        CompletedIssue finished = Seed(NewIssue().WithTransitionedAt(Earlier).Completed());
        _pendingPostmortems.Wait(finished.Id.Value, Later);
        PausedHostsDispatchPauseQueries pauses = new(new PausedHost("github.com", Earlier, 1, Later));

        // Act
        SelectionOutcome outcome = await BuildSelector(dispatchPauseQueries: pauses).SelectAsync(TestContext.Current.CancellationToken);

        // Assert
        outcome.ShouldBeOfType<SelectionOutcome.NoCandidates>();
    }

    [Fact]
    public async Task WhenAPostmortemsIssueIsGoneAndNothingElseWaits_GrantsItSoItIsDropped()
    {
        // Arrange
        IssueId goneIssueId = IssueId.From(Guid.NewGuid());
        _pendingPostmortems.Wait(goneIssueId.Value, Later);

        // Act
        SelectionOutcome outcome = await BuildSelector().SelectAsync(TestContext.Current.CancellationToken);

        // Assert
        outcome.ShouldBeOfType<SelectionOutcome.PostmortemGranted>().IssueId.ShouldBe(goneIssueId);
    }

    [Fact]
    public async Task WhenAPostmortemsIssueIsGoneAndAnIssueWaits_ClaimsTheIssue()
    {
        // Arrange
        _pendingPostmortems.Wait(Guid.NewGuid(), Earlier);
        TriageQueuedIssue queued = Seed(NewIssue().TriageQueued());

        // Act
        SelectionOutcome outcome = await BuildSelector().SelectAsync(TestContext.Current.CancellationToken);

        // Assert
        outcome.ShouldBeOfType<SelectionOutcome.Selected>().Candidate.Issue.Id.ShouldBe(queued.Id);
    }

    [Fact]
    public async Task WhenAPostmortemsRepositoryIsGoneAndNothingElseWaits_GrantsItSoItIsDropped()
    {
        // Arrange — the repository no longer resolves, so it is neither eligible nor dispatchable
        CompletedIssue finished = Seed(NewIssue().WithTransitionedAt(Earlier).Completed());
        _pendingPostmortems.Wait(finished.Id.Value, Later);

        // Act
        SelectionOutcome outcome = await BuildSelector(
                repositoryDispatchQueries: new StubRepositoryDispatchQueries(null),
                eligible: [])
            .SelectAsync(TestContext.Current.CancellationToken);

        // Assert
        outcome.ShouldBeOfType<SelectionOutcome.PostmortemGranted>().IssueId.ShouldBe(finished.Id);
    }

    private IssueBuilder NewIssue() => new IssueBuilder().WithMonitoredRepositoryId(_repositoryId);

    private T Seed<T>(T issue)
        where T : Issue
    {
        _dbContext.Set<Issue>().Add(issue);
        _dbContext.SaveChanges();
        _dbContext.ChangeTracker.Clear();
        return issue;
    }

    private DispatchCandidateSelector BuildSelector(
        IDispatchPauseQueries? dispatchPauseQueries = null,
        IRepositoryDispatchQueries? repositoryDispatchQueries = null,
        EligibleRepository[]? eligible = null)
    {
        EligibleRepository[] repositories = eligible
            ?? [new EligibleRepository(_repositoryId.Value, Position: 0, MaxConcurrentWorkers: 5, Host: "github.com")];

        return new DispatchCandidateSelector(
            _dbContext,
            repositoryDispatchQueries ?? new StubRepositoryDispatchQueries(DispatchInfo),
            new StubRepositoryEligibilityQuery(repositories),
            new InFlightWorkerCountQuery(_dbContext, new NullWorkerRunQueries()),
            ClaimTimeRecheckFactory.Create(_dbContext, new StubIssueBlockerQueries(), new CapturingDomainEventDispatcher(), null),
            dispatchPauseQueries ?? new NullDispatchPauseQueries(),
            _pendingPostmortems,
            NullLogger<DispatchCandidateSelector>.Instance);
    }

    // Stub that returns exactly the provided eligible repositories (with positions).
    private sealed class StubRepositoryEligibilityQuery(IReadOnlyCollection<EligibleRepository> eligibleRepositories)
        : IRepositoryEligibilityQuery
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
            => Task.FromResult<IReadOnlyDictionary<Guid, string>>(new Dictionary<Guid, string>());
    }
}
