using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Commands;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Domain.Events;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Accounts;
using Foundry.Modules.Monitoring.Features.Accounts.Tokens;
using Foundry.Modules.Monitoring.Features.Eligibility;
using Foundry.Modules.Monitoring.Features.Providers;
using Foundry.Modules.Monitoring.Features.Providers.Checks;
using Foundry.Modules.Monitoring.Features.Providers.Comments;
using Foundry.Modules.Monitoring.Features.Providers.Feedback;
using Foundry.Modules.Monitoring.Features.Polling;
using Foundry.Modules.Monitoring.Features.Webhooks.Nudges;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.UnitTests.Fakes.Monitoring;
using Foundry.UnitTests.Fakes.Workers;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Features.Polling.RepositoryPollerTests;

public sealed class PollAsync : IAsyncDisposable
{
    private static readonly string CurrentGitHubVersion = TokenPermissions.VersionFor(ProviderTypes.GitHub);

    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;
    private readonly CapturingIntegrationEventDispatcher _dispatcher;
    private readonly CapturingEligibilityEvaluator _eligibilityEvaluator;
    private readonly WebhookNudgeQueue _nudgeQueue = new(NullLogger<WebhookNudgeQueue>.Instance);
    private readonly RepositoryPoller _sut;

    private static readonly DateTimeOffset Now = new(2026, 5, 27, 12, 0, 0, TimeSpan.Zero);

    private static RepositorySlug ValidSlug =>
        RepositorySlug.Create("owner/repo").ValueOrThrow();

    public PollAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        DbContextOptions<FoundryDbContext> options = new DbContextOptionsBuilder<FoundryDbContext>()
            .UseSqlite(_connection)
            .Options;

        _dbContext = new FoundryDbContext(options);
        _dbContext.Database.EnsureCreated();
        _dispatcher = new CapturingIntegrationEventDispatcher();
        _eligibilityEvaluator = new CapturingEligibilityEvaluator();
        _sut = new RepositoryPoller(
            new StubIssueQueries(),
            _dbContext,
            new NullDomainEventDispatcher(),
            _dispatcher,
            _eligibilityEvaluator,
            UnusedBranchRuleEnforcer.Create(),
            _nudgeQueue,
            new PostedCommentRegistry(_dbContext),
            new FakeChecksRuns(),
            new FakeChecksRuns(),
            NullLogger<RepositoryPoller>.Instance);
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _dbContext.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private MonitoredRepository SeedRepository()
    {
        MonitoredRepository repository = MonitoredRepository.Create(ValidSlug, "github.com", null).ValueOrThrow();
        _dbContext.Set<MonitoredRepository>().Add(repository);
        _dbContext.SaveChanges();
        return repository;
    }

    [Fact]
    public async Task RunBranchRulesStep_WhenEligibilityChanges_DispatchesTheChangeAfterTheSave()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        CapturingDomainEventDispatcher domainEvents = new();
        RepositoryPoller sut = new(new StubIssueQueries(), _dbContext, domainEvents, _dispatcher, _eligibilityEvaluator, UnusedBranchRuleEnforcer.Create(), _nudgeQueue, new PostedCommentRegistry(_dbContext), new FakeChecksRuns(), new FakeChecksRuns(), NullLogger<RepositoryPoller>.Instance);

        // Act
        await sut.RunBranchRulesStepAsync(repository, Now, CancellationToken.None);

        // Assert
        domainEvents.DispatchedEvents.ShouldBe([new RepositoryEligibilityChanged(repository.Id)]);
        repository.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenProviderReturnsNewIssue_RaisesIssueDetectedEvent()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        ProviderIssue newIssue = new(
            Number: 1,
            Title: "Fix bug",
            Author: "octocat",
            Url: "https://github.com/owner/repo/issues/1",
            Labels: ["bug"],
            IssueKindLabel: "bug");
        StubIssueProvider provider = new([newIssue]);

        // Act
        Result result = await _sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        IssueDetected detected = _dispatcher.DispatchedEvents
            .OfType<IssueDetected>()
            .ShouldHaveSingleItem();
        detected.ShouldSatisfyAllConditions(
            () => detected.MonitoredRepositoryId.ShouldBe(repository.Id),
            () => detected.IssueNumber.ShouldBe(1),
            () => detected.Title.ShouldBe("Fix bug"),
            () => detected.Author.ShouldBe("octocat"),
            () => detected.Url.ShouldBe("https://github.com/owner/repo/issues/1"),
            () => detected.Labels.ShouldBe(["bug"]),
            () => detected.IssueKindLabel.ShouldBe("bug"));
    }

    [Fact]
    public async Task WhenKnownIssueIsUnchanged_RaisesNoEvents()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        ProviderIssue existingIssue = new(
            Number: 5,
            Title: "Existing",
            Author: "octocat",
            Url: "https://github.com/owner/repo/issues/5",
            Labels: ["bug"],
            IssueKindLabel: "bug");

        IssueSnapshot snapshot = new("Existing", ["bug"]);
        StubIssueQueries issueQueries = new(
            new HashSet<int> { 5 },
            new Dictionary<int, IssueSnapshot> { [5] = snapshot });

        RepositoryPoller sut = new(issueQueries, _dbContext, new NullDomainEventDispatcher(), _dispatcher, _eligibilityEvaluator, UnusedBranchRuleEnforcer.Create(), _nudgeQueue, new PostedCommentRegistry(_dbContext), new FakeChecksRuns(), new FakeChecksRuns(), NullLogger<RepositoryPoller>.Instance);
        StubIssueProvider provider = new([existingIssue]);

        // Act
        Result result = await sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        _dispatcher.DispatchedEvents.OfType<IssueDetected>().ShouldBeEmpty();
        _dispatcher.DispatchedEvents.OfType<IssueDetailsChanged>().ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenKnownIssueHasBodyOnlyChange_RaisesNoIssueDetailsChangedEvent()
    {
        // Arrange — only the body changed; title and labels are identical.
        // After removing body from HasDetailsChanged, this must produce no IssueDetailsChanged event.
        MonitoredRepository repository = SeedRepository();
        ProviderIssue updatedIssue = new(
            Number: 7,
            Title: "Same Title",
            Author: "octocat",
            Url: "https://github.com/owner/repo/issues/7",
            Labels: ["bug"],
            IssueKindLabel: "bug");

        IssueSnapshot oldSnapshot = new("Same Title", ["bug"]);
        StubIssueQueries issueQueries = new(
            new HashSet<int> { 7 },
            new Dictionary<int, IssueSnapshot> { [7] = oldSnapshot });

        RepositoryPoller sut = new(issueQueries, _dbContext, new NullDomainEventDispatcher(), _dispatcher, _eligibilityEvaluator, UnusedBranchRuleEnforcer.Create(), _nudgeQueue, new PostedCommentRegistry(_dbContext), new FakeChecksRuns(), new FakeChecksRuns(), NullLogger<RepositoryPoller>.Instance);
        StubIssueProvider provider = new([updatedIssue]);

        // Act
        Result result = await sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        _dispatcher.DispatchedEvents.OfType<IssueDetailsChanged>().ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenKnownIssueHasChangedTitle_RaisesIssueDetailsChangedEvent()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        ProviderIssue updatedIssue = new(
            Number: 7,
            Title: "Updated Title",
            Author: "octocat",
            Url: "https://github.com/owner/repo/issues/7",
            Labels: ["bug"],
            IssueKindLabel: "bug");

        IssueSnapshot oldSnapshot = new("Old Title", ["bug"]);
        StubIssueQueries issueQueries = new(
            new HashSet<int> { 7 },
            new Dictionary<int, IssueSnapshot> { [7] = oldSnapshot });

        RepositoryPoller sut = new(issueQueries, _dbContext, new NullDomainEventDispatcher(), _dispatcher, _eligibilityEvaluator, UnusedBranchRuleEnforcer.Create(), _nudgeQueue, new PostedCommentRegistry(_dbContext), new FakeChecksRuns(), new FakeChecksRuns(), NullLogger<RepositoryPoller>.Instance);
        StubIssueProvider provider = new([updatedIssue]);

        // Act
        Result result = await sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        IssueDetailsChanged changed = _dispatcher.DispatchedEvents
            .OfType<IssueDetailsChanged>()
            .ShouldHaveSingleItem();
        changed.ShouldSatisfyAllConditions(
            () => changed.MonitoredRepositoryId.ShouldBe(repository.Id),
            () => changed.IssueNumber.ShouldBe(7),
            () => changed.Title.ShouldBe("Updated Title"),
            () => changed.Labels.ShouldBe(["bug"]));
    }

    [Fact]
    public async Task WhenKnownIssueHasLabelsSameSetDifferentOrder_RaisesNoEvents()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        ProviderIssue issue = new(
            Number: 3,
            Title: "Same",
            Author: "octocat",
            Url: "https://github.com/owner/repo/issues/3",
            Labels: ["feature", "bug"],
            IssueKindLabel: "bug");

        IssueSnapshot snapshot = new("Same", ["bug", "feature"]);
        StubIssueQueries issueQueries = new(
            new HashSet<int> { 3 },
            new Dictionary<int, IssueSnapshot> { [3] = snapshot });

        RepositoryPoller sut = new(issueQueries, _dbContext, new NullDomainEventDispatcher(), _dispatcher, _eligibilityEvaluator, UnusedBranchRuleEnforcer.Create(), _nudgeQueue, new PostedCommentRegistry(_dbContext), new FakeChecksRuns(), new FakeChecksRuns(), NullLogger<RepositoryPoller>.Instance);
        StubIssueProvider provider = new([issue]);

        // Act
        Result result = await sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        _dispatcher.DispatchedEvents.OfType<IssueDetected>().ShouldBeEmpty();
        _dispatcher.DispatchedEvents.OfType<IssueDetailsChanged>().ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenKnownIssueHasDifferentLabelSet_RaisesIssueDetailsChangedEvent()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        ProviderIssue issue = new(
            Number: 9,
            Title: "Same",
            Author: "octocat",
            Url: "https://github.com/owner/repo/issues/9",
            Labels: ["bug", "priority"],
            IssueKindLabel: "bug");

        IssueSnapshot snapshot = new("Same", ["bug"]);
        StubIssueQueries issueQueries = new(
            new HashSet<int> { 9 },
            new Dictionary<int, IssueSnapshot> { [9] = snapshot });

        RepositoryPoller sut = new(issueQueries, _dbContext, new NullDomainEventDispatcher(), _dispatcher, _eligibilityEvaluator, UnusedBranchRuleEnforcer.Create(), _nudgeQueue, new PostedCommentRegistry(_dbContext), new FakeChecksRuns(), new FakeChecksRuns(), NullLogger<RepositoryPoller>.Instance);
        StubIssueProvider provider = new([issue]);

        // Act
        Result result = await sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        IssueDetailsChanged changed = _dispatcher.DispatchedEvents
            .OfType<IssueDetailsChanged>()
            .ShouldHaveSingleItem();
        changed.IssueKindLabel.ShouldBe("bug");
    }

    [Fact]
    public async Task WhenProviderFails_ReturnsFailureAndRaisesNoEvents()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        Error providerError = new("GitHub.Unavailable", "Service unavailable");
        FailingIssueProvider provider = new(providerError);

        // Act
        Result result = await _sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        Result.Failure failure = result.ShouldBeOfType<Result.Failure>();
        failure.Error.ShouldBe(providerError);
        _dispatcher.DispatchedEvents.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenProviderReturnsMultipleNewIssues_RaisesMultipleIssueDetectedEvents()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        ProviderIssue issue1 = new(
            Number: 10,
            Title: "Issue Ten",
            Author: "user",
            Url: "https://github.com/owner/repo/issues/10",
            Labels: [],
            IssueKindLabel: "feature");
        ProviderIssue issue2 = new(
            Number: 11,
            Title: "Issue Eleven",
            Author: "user",
            Url: "https://github.com/owner/repo/issues/11",
            Labels: [],
            IssueKindLabel: "feature");
        StubIssueProvider provider = new([issue1, issue2]);

        // Act
        Result result = await _sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        IReadOnlyList<IssueDetected> detected = _dispatcher.DispatchedEvents
            .OfType<IssueDetected>()
            .ToList();
        detected.Count.ShouldBe(2);
        detected.ShouldContain(e => e.IssueNumber == 10);
        detected.ShouldContain(e => e.IssueNumber == 11);
    }

    [Fact]
    public async Task WhenKnownIssueExists_RaisesIssueDependenciesDetectedEvent()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        StubIssueQueries issueQueries = new(
            knownNumbers: new HashSet<int> { 42 },
            snapshots: new Dictionary<int, IssueSnapshot>(),
            dispatchCandidateNumbers: new HashSet<int> { 42 });
        RepositoryPoller sut = new(issueQueries, _dbContext, new NullDomainEventDispatcher(), _dispatcher, _eligibilityEvaluator, UnusedBranchRuleEnforcer.Create(), _nudgeQueue, new PostedCommentRegistry(_dbContext), new FakeChecksRuns(), new FakeChecksRuns(), NullLogger<RepositoryPoller>.Instance);
        StubIssueProvider provider = new([]);

        // Act
        Result result = await sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        IssueDependenciesDetected detected = _dispatcher.DispatchedEvents
            .OfType<IssueDependenciesDetected>()
            .ShouldHaveSingleItem();
        detected.ShouldSatisfyAllConditions(
            () => detected.MonitoredRepositoryId.ShouldBe(repository.Id),
            () => detected.IssueNumber.ShouldBe(42),
            () => detected.BlockedByIssueNumbers.ShouldBeEmpty());
    }

    [Fact]
    public async Task WhenProviderReturnsDependencies_EventCarriesBlockedByIssueNumbers()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        Dictionary<int, Result<IReadOnlyList<int>>> dependencyResults = new()
        {
            [42] = Result<IReadOnlyList<int>>.Ok([10, 20]),
        };
        StubIssueQueries issueQueries = new(
            knownNumbers: new HashSet<int> { 42 },
            snapshots: new Dictionary<int, IssueSnapshot>(),
            dispatchCandidateNumbers: new HashSet<int> { 42 });
        RepositoryPoller sut = new(issueQueries, _dbContext, new NullDomainEventDispatcher(), _dispatcher, _eligibilityEvaluator, UnusedBranchRuleEnforcer.Create(), _nudgeQueue, new PostedCommentRegistry(_dbContext), new FakeChecksRuns(), new FakeChecksRuns(), NullLogger<RepositoryPoller>.Instance);
        StubIssueProvider provider = new([], dependencyResults);

        // Act
        Result result = await sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        IssueDependenciesDetected detected = _dispatcher.DispatchedEvents
            .OfType<IssueDependenciesDetected>()
            .ShouldHaveSingleItem();
        detected.BlockedByIssueNumbers.ShouldBe([10, 20]);
    }

    [Fact]
    public async Task WhenProviderReturnsEmptyDependencies_EventRaisedWithEmptyBlockedByList()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        Dictionary<int, Result<IReadOnlyList<int>>> dependencyResults = new()
        {
            [7] = Result<IReadOnlyList<int>>.Ok([]),
        };
        StubIssueQueries issueQueries = new(
            knownNumbers: new HashSet<int> { 7 },
            snapshots: new Dictionary<int, IssueSnapshot>(),
            dispatchCandidateNumbers: new HashSet<int> { 7 });
        RepositoryPoller sut = new(issueQueries, _dbContext, new NullDomainEventDispatcher(), _dispatcher, _eligibilityEvaluator, UnusedBranchRuleEnforcer.Create(), _nudgeQueue, new PostedCommentRegistry(_dbContext), new FakeChecksRuns(), new FakeChecksRuns(), NullLogger<RepositoryPoller>.Instance);
        StubIssueProvider provider = new([], dependencyResults);

        // Act
        Result result = await sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        IssueDependenciesDetected detected = _dispatcher.DispatchedEvents
            .OfType<IssueDependenciesDetected>()
            .ShouldHaveSingleItem();
        detected.BlockedByIssueNumbers.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenGetDependenciesFailsForOneIssue_SkipsThatIssueAndRaisesEventsForOthers()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        Error dependencyError = new("GitHub.RateLimited", "Rate limited");
        Dictionary<int, Result<IReadOnlyList<int>>> dependencyResults = new()
        {
            [5] = Result<IReadOnlyList<int>>.Fail(dependencyError),
            [6] = Result<IReadOnlyList<int>>.Ok([99]),
        };
        StubIssueQueries issueQueries = new(
            knownNumbers: new HashSet<int> { 5, 6 },
            snapshots: new Dictionary<int, IssueSnapshot>(),
            dispatchCandidateNumbers: new HashSet<int> { 5, 6 });
        RepositoryPoller sut = new(issueQueries, _dbContext, new NullDomainEventDispatcher(), _dispatcher, _eligibilityEvaluator, UnusedBranchRuleEnforcer.Create(), _nudgeQueue, new PostedCommentRegistry(_dbContext), new FakeChecksRuns(), new FakeChecksRuns(), NullLogger<RepositoryPoller>.Instance);
        StubIssueProvider provider = new([], dependencyResults);

        // Act
        Result result = await sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        IReadOnlyList<IssueDependenciesDetected> detectedEvents = _dispatcher.DispatchedEvents
            .OfType<IssueDependenciesDetected>()
            .ToList();
        detectedEvents.Count.ShouldBe(1);
        detectedEvents.ShouldContain(e => e.IssueNumber == 6);
        detectedEvents.ShouldNotContain(e => e.IssueNumber == 5);
    }

    [Fact]
    public async Task WhenNewIssueDetectedInSameCycle_AlsoGetsDependencyCheck()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        ProviderIssue newIssue = new(
            Number: 15,
            Title: "New issue",
            Author: "octocat",
            Url: "https://github.com/owner/repo/issues/15",
            Labels: [],
            IssueKindLabel: "feature");

        // Pass 1: issue 15 is new (not in initial known numbers).
        // After dispatch, issue 15 is now persisted — the dependency pass re-queries dispatch
        // candidates and gets {15, 16}, so both get a dependency check.
        StubIssueQueries issueQueries = new(
            knownNumbers: new HashSet<int> { 16 },
            snapshots: new Dictionary<int, IssueSnapshot>(),
            dispatchCandidateNumbers: new HashSet<int> { 15, 16 });

        RepositoryPoller sut = new(issueQueries, _dbContext, new NullDomainEventDispatcher(), _dispatcher, _eligibilityEvaluator, UnusedBranchRuleEnforcer.Create(), _nudgeQueue, new PostedCommentRegistry(_dbContext), new FakeChecksRuns(), new FakeChecksRuns(), NullLogger<RepositoryPoller>.Instance);
        StubIssueProvider provider = new([newIssue]);

        // Act
        Result result = await sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        IReadOnlyList<IssueDependenciesDetected> dependencyEvents = _dispatcher.DispatchedEvents
            .OfType<IssueDependenciesDetected>()
            .ToList();
        dependencyEvents.Count.ShouldBe(2);
        dependencyEvents.ShouldContain(e => e.IssueNumber == 15);
        dependencyEvents.ShouldContain(e => e.IssueNumber == 16);
    }

    [Fact]
    public async Task WhenReviewIssueIsClosedOnProvider_RaisesProviderIssueClosed()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        ReviewIssueInfo reviewIssue = new(
            IssueNumber: 42,
            PullRequestUrl: "https://github.com/owner/repo/pull/99",
            FeedbackCutoffAt: Now, VerifiedHeadSha: VerifiedHead, ChecksPassed: true, IsPullRequestMarkedReady: false, BranchName: "feat/branch", EnteredReviewAt: DateTimeOffset.UnixEpoch, RebaseConflictAttempts: 0, RebaseConflictAttemptLimit: 2);
        StubIssueQueries issueQueries = new(
            new HashSet<int>(),
            new Dictionary<int, IssueSnapshot>(),
            dispatchCandidateNumbers: null,
            reviewIssues: [reviewIssue]);

        Dictionary<int, Result<bool>> isClosedResults = new()
        {
            [42] = Result<bool>.Ok(true),
        };
        StubIssueProvider provider = new([], isClosedResults: isClosedResults);
        RepositoryPoller sut = new(issueQueries, _dbContext, new NullDomainEventDispatcher(), _dispatcher, _eligibilityEvaluator, UnusedBranchRuleEnforcer.Create(), _nudgeQueue, new PostedCommentRegistry(_dbContext), new FakeChecksRuns(), new FakeChecksRuns(), NullLogger<RepositoryPoller>.Instance);

        // Act
        Result result = await sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        ProviderIssueClosed closed = _dispatcher.DispatchedEvents
            .OfType<ProviderIssueClosed>()
            .ShouldHaveSingleItem();
        closed.ShouldSatisfyAllConditions(
            () => closed.RepositoryId.ShouldBe(repository.Id),
            () => closed.IssueNumber.ShouldBe(42));
    }

    [Fact]
    public async Task WhenReviewIssuePullRequestIsClosedWithoutMerge_RaisesProviderPullRequestClosed()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        string prUrl = "https://github.com/owner/repo/pull/99";
        ReviewIssueInfo reviewIssue = new(IssueNumber: 42, PullRequestUrl: prUrl, FeedbackCutoffAt: Now, VerifiedHeadSha: VerifiedHead, ChecksPassed: true, IsPullRequestMarkedReady: false, BranchName: "feat/branch", EnteredReviewAt: DateTimeOffset.UnixEpoch, RebaseConflictAttempts: 0, RebaseConflictAttemptLimit: 2);
        StubIssueQueries issueQueries = new(
            new HashSet<int>(),
            new Dictionary<int, IssueSnapshot>(),
            dispatchCandidateNumbers: null,
            reviewIssues: [reviewIssue]);

        Dictionary<int, Result<bool>> isClosedResults = new()
        {
            [42] = Result<bool>.Ok(false),
        };
        Dictionary<string, Result<PullRequestState>> prStatusResults = new()
        {
            [prUrl] = Result<PullRequestState>.Ok(new PullRequestState.Closed()),
        };
        StubIssueProvider provider = new([], isClosedResults: isClosedResults, pullRequestStateResults: prStatusResults);
        RepositoryPoller sut = new(issueQueries, _dbContext, new NullDomainEventDispatcher(), _dispatcher, _eligibilityEvaluator, UnusedBranchRuleEnforcer.Create(), _nudgeQueue, new PostedCommentRegistry(_dbContext), new FakeChecksRuns(), new FakeChecksRuns(), NullLogger<RepositoryPoller>.Instance);

        // Act
        Result result = await sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        ProviderPullRequestClosed closed = _dispatcher.DispatchedEvents
            .OfType<ProviderPullRequestClosed>()
            .ShouldHaveSingleItem();
        closed.ShouldSatisfyAllConditions(
            () => closed.RepositoryId.ShouldBe(repository.Id),
            () => closed.IssueNumber.ShouldBe(42));
    }

    [Fact]
    public async Task WhenAReviewStepIssueIsClosedOnProvider_RaisesProviderIssueClosed()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        StubIssueQueries issueQueries = new(
            new HashSet<int>(),
            new Dictionary<int, IssueSnapshot>(),
            dispatchCandidateNumbers: null,
            reviewStepIssues: [new ReviewStepIssueInfo(42, "https://github.com/owner/repo/pull/99")]);
        Dictionary<int, Result<bool>> isClosedResults = new()
        {
            [42] = Result<bool>.Ok(true),
        };
        StubIssueProvider provider = new([], isClosedResults: isClosedResults);
        RepositoryPoller sut = new(issueQueries, _dbContext, new NullDomainEventDispatcher(), _dispatcher, _eligibilityEvaluator, UnusedBranchRuleEnforcer.Create(), _nudgeQueue, new PostedCommentRegistry(_dbContext), new FakeChecksRuns(), new FakeChecksRuns(), NullLogger<RepositoryPoller>.Instance);

        // Act
        Result result = await sut.PollAsync(repository, provider, Now, TestContext.Current.CancellationToken);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        _dispatcher.DispatchedEvents.OfType<ProviderIssueClosed>().ShouldHaveSingleItem().IssueNumber.ShouldBe(42);
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    public async Task WhenAReviewStepIssuePullRequestIsRead_RaisesProviderPullRequestClosedOnlyWhenClosedUnmerged(
        bool isClosed,
        bool isMerged,
        bool expectClosed)
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        string prUrl = "https://github.com/owner/repo/pull/99";
        StubIssueQueries issueQueries = new(
            new HashSet<int>(),
            new Dictionary<int, IssueSnapshot>(),
            dispatchCandidateNumbers: null,
            reviewStepIssues: [new ReviewStepIssueInfo(42, prUrl)]);
        Dictionary<int, Result<bool>> isClosedResults = new()
        {
            [42] = Result<bool>.Ok(false),
        };
        Dictionary<string, Result<PullRequestState>> prStatusResults = new()
        {
            [prUrl] = StateOf(isClosed, isMerged),
        };
        StubIssueProvider provider = new([], isClosedResults: isClosedResults, pullRequestStateResults: prStatusResults);
        RepositoryPoller sut = new(issueQueries, _dbContext, new NullDomainEventDispatcher(), _dispatcher, _eligibilityEvaluator, UnusedBranchRuleEnforcer.Create(), _nudgeQueue, new PostedCommentRegistry(_dbContext), new FakeChecksRuns(), new FakeChecksRuns(), NullLogger<RepositoryPoller>.Instance);

        // Act
        await sut.PollAsync(repository, provider, Now, TestContext.Current.CancellationToken);

        // Assert
        _dispatcher.DispatchedEvents.OfType<ProviderPullRequestClosed>().Any().ShouldBe(expectClosed);
    }

    [Fact]
    public async Task WhenAReviewStepIssuePullRequestReadFails_RaisesNothing()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        string prUrl = "https://github.com/owner/repo/pull/99";
        StubIssueQueries issueQueries = new(
            new HashSet<int>(),
            new Dictionary<int, IssueSnapshot>(),
            dispatchCandidateNumbers: null,
            reviewStepIssues: [new ReviewStepIssueInfo(42, prUrl)]);
        StubIssueProvider provider = new(
            [],
            pullRequestStateResults: new Dictionary<string, Result<PullRequestState>>
            {
                [prUrl] = Result<PullRequestState>.Fail(PullRequestStateErrors.MissingHead()),
            });
        RepositoryPoller sut = new(issueQueries, _dbContext, new NullDomainEventDispatcher(), _dispatcher, _eligibilityEvaluator, UnusedBranchRuleEnforcer.Create(), _nudgeQueue, new PostedCommentRegistry(_dbContext), new FakeChecksRuns(), new FakeChecksRuns(), NullLogger<RepositoryPoller>.Instance);

        // Act
        await sut.PollAsync(repository, provider, Now, TestContext.Current.CancellationToken);

        // Assert
        _dispatcher.DispatchedEvents.OfType<ProviderPullRequestClosed>().ShouldBeEmpty();
        _dispatcher.DispatchedEvents.OfType<ProviderIssueClosed>().ShouldBeEmpty();
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    public async Task WhenAQueuedOrHeldRevisionsPullRequestIsRead_RaisesProviderPullRequestClosedOnlyWhenClosedUnmerged(
        bool isClosed,
        bool isMerged,
        bool expectClosed)
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        string prUrl = "https://github.com/owner/repo/pull/98";
        StubIssueQueries issueQueries = new(
            new HashSet<int>(),
            new Dictionary<int, IssueSnapshot>(),
            dispatchCandidateNumbers: null,
            queuedRevisions: [new QueuedRevisionIssueInfo(43, prUrl)]);
        Dictionary<string, Result<PullRequestState>> prStatusResults = new()
        {
            [prUrl] = StateOf(isClosed, isMerged),
        };
        StubIssueProvider provider = new([], pullRequestStateResults: prStatusResults);
        RepositoryPoller sut = new(issueQueries, _dbContext, new NullDomainEventDispatcher(), _dispatcher, _eligibilityEvaluator, UnusedBranchRuleEnforcer.Create(), _nudgeQueue, new PostedCommentRegistry(_dbContext), new FakeChecksRuns(), new FakeChecksRuns(), NullLogger<RepositoryPoller>.Instance);

        // Act
        await sut.PollAsync(repository, provider, Now, TestContext.Current.CancellationToken);

        // Assert
        _dispatcher.DispatchedEvents.OfType<ProviderPullRequestClosed>()
            .Select(closed => closed.IssueNumber)
            .ShouldBe(expectClosed ? [43] : []);
    }

    [Fact]
    public async Task WhenReviewIssueIsOpenAndPullRequestIsOpen_RaisesNoReviewStatusEvents()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        string prUrl = "https://github.com/owner/repo/pull/99";
        ReviewIssueInfo reviewIssue = new(IssueNumber: 42, PullRequestUrl: prUrl, FeedbackCutoffAt: Now, VerifiedHeadSha: VerifiedHead, ChecksPassed: true, IsPullRequestMarkedReady: false, BranchName: "feat/branch", EnteredReviewAt: DateTimeOffset.UnixEpoch, RebaseConflictAttempts: 0, RebaseConflictAttemptLimit: 2);
        StubIssueQueries issueQueries = new(
            new HashSet<int>(),
            new Dictionary<int, IssueSnapshot>(),
            dispatchCandidateNumbers: null,
            reviewIssues: [reviewIssue]);

        Dictionary<int, Result<bool>> isClosedResults = new()
        {
            [42] = Result<bool>.Ok(false),
        };
        Dictionary<string, Result<PullRequestState>> prStatusResults = new()
        {
            [prUrl] = Result<PullRequestState>.Ok(new PullRequestState.Open(CommitSha.From(VerifiedHead), IsDraft: false)),
        };
        StubIssueProvider provider = new([], isClosedResults: isClosedResults, pullRequestStateResults: prStatusResults);
        RepositoryPoller sut = new(issueQueries, _dbContext, new NullDomainEventDispatcher(), _dispatcher, _eligibilityEvaluator, UnusedBranchRuleEnforcer.Create(), _nudgeQueue, new PostedCommentRegistry(_dbContext), new FakeChecksRuns(), new FakeChecksRuns(), NullLogger<RepositoryPoller>.Instance);

        // Act
        Result result = await sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        _dispatcher.DispatchedEvents.OfType<ProviderIssueClosed>().ShouldBeEmpty();
        _dispatcher.DispatchedEvents.OfType<ProviderPullRequestClosed>().ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenIsIssueClosedFailsForOneReviewIssue_SkipsThatIssueAndContinues()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        string prUrl = "https://github.com/owner/repo/pull/200";
        ReviewIssueInfo failingIssue = new(
            IssueNumber: 10,
            PullRequestUrl: "https://github.com/owner/repo/pull/100",
            FeedbackCutoffAt: Now, VerifiedHeadSha: VerifiedHead, ChecksPassed: true, IsPullRequestMarkedReady: false, BranchName: "feat/branch", EnteredReviewAt: DateTimeOffset.UnixEpoch, RebaseConflictAttempts: 0, RebaseConflictAttemptLimit: 2);
        ReviewIssueInfo successIssue = new(IssueNumber: 20, PullRequestUrl: prUrl, FeedbackCutoffAt: Now, VerifiedHeadSha: VerifiedHead, ChecksPassed: true, IsPullRequestMarkedReady: false, BranchName: "feat/branch", EnteredReviewAt: DateTimeOffset.UnixEpoch, RebaseConflictAttempts: 0, RebaseConflictAttemptLimit: 2);
        StubIssueQueries issueQueries = new(
            new HashSet<int>(),
            new Dictionary<int, IssueSnapshot>(),
            dispatchCandidateNumbers: null,
            reviewIssues: [failingIssue, successIssue]);

        Error providerError = new("GitHub.RateLimited", "Rate limited");
        Dictionary<int, Result<bool>> isClosedResults = new()
        {
            [10] = Result<bool>.Fail(providerError),
            [20] = Result<bool>.Ok(true),
        };
        StubIssueProvider provider = new([], isClosedResults: isClosedResults);
        RepositoryPoller sut = new(issueQueries, _dbContext, new NullDomainEventDispatcher(), _dispatcher, _eligibilityEvaluator, UnusedBranchRuleEnforcer.Create(), _nudgeQueue, new PostedCommentRegistry(_dbContext), new FakeChecksRuns(), new FakeChecksRuns(), NullLogger<RepositoryPoller>.Instance);

        // Act
        Result result = await sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        IReadOnlyList<ProviderIssueClosed> closedEvents = _dispatcher.DispatchedEvents
            .OfType<ProviderIssueClosed>()
            .ToList();
        closedEvents.Count.ShouldBe(1);
        closedEvents.ShouldContain(e => e.IssueNumber == 20);
        closedEvents.ShouldNotContain(e => e.IssueNumber == 10);
    }

    [Fact]
    public async Task WhenReviewIssuePullRequestIsClosedAndMerged_RaisesNoEvents()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        string prUrl = "https://github.com/owner/repo/pull/99";
        ReviewIssueInfo reviewIssue = new(IssueNumber: 42, PullRequestUrl: prUrl, FeedbackCutoffAt: Now, VerifiedHeadSha: VerifiedHead, ChecksPassed: true, IsPullRequestMarkedReady: false, BranchName: "feat/branch", EnteredReviewAt: DateTimeOffset.UnixEpoch, RebaseConflictAttempts: 0, RebaseConflictAttemptLimit: 2);
        StubIssueQueries issueQueries = new(
            new HashSet<int>(),
            new Dictionary<int, IssueSnapshot>(),
            dispatchCandidateNumbers: null,
            reviewIssues: [reviewIssue]);

        Dictionary<int, Result<bool>> isClosedResults = new()
        {
            [42] = Result<bool>.Ok(false),
        };
        Dictionary<string, Result<PullRequestState>> prStatusResults = new()
        {
            [prUrl] = Result<PullRequestState>.Ok(new PullRequestState.Merged()),
        };
        StubIssueProvider provider = new([], isClosedResults: isClosedResults, pullRequestStateResults: prStatusResults);
        RepositoryPoller sut = new(issueQueries, _dbContext, new NullDomainEventDispatcher(), _dispatcher, _eligibilityEvaluator, UnusedBranchRuleEnforcer.Create(), _nudgeQueue, new PostedCommentRegistry(_dbContext), new FakeChecksRuns(), new FakeChecksRuns(), NullLogger<RepositoryPoller>.Instance);

        // Act
        Result result = await sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        _dispatcher.DispatchedEvents.OfType<ProviderIssueClosed>().ShouldBeEmpty();
        _dispatcher.DispatchedEvents.OfType<ProviderPullRequestClosed>().ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenPullRequestReadFailsForReviewIssue_SkipsThatIssue()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        string prUrl = "https://github.com/owner/repo/pull/99";
        ReviewIssueInfo reviewIssue = new(IssueNumber: 42, PullRequestUrl: prUrl, FeedbackCutoffAt: Now, VerifiedHeadSha: VerifiedHead, ChecksPassed: true, IsPullRequestMarkedReady: false, BranchName: "feat/branch", EnteredReviewAt: DateTimeOffset.UnixEpoch, RebaseConflictAttempts: 0, RebaseConflictAttemptLimit: 2);
        StubIssueQueries issueQueries = new(
            new HashSet<int>(),
            new Dictionary<int, IssueSnapshot>(),
            dispatchCandidateNumbers: null,
            reviewIssues: [reviewIssue]);

        Dictionary<int, Result<bool>> isClosedResults = new()
        {
            [42] = Result<bool>.Ok(false),
        };
        Error providerError = new("GitHub.Unavailable", "Service unavailable");
        Dictionary<string, Result<PullRequestState>> prStatusResults = new()
        {
            [prUrl] = Result<PullRequestState>.Fail(providerError),
        };
        StubIssueProvider provider = new([], isClosedResults: isClosedResults, pullRequestStateResults: prStatusResults);
        RepositoryPoller sut = new(issueQueries, _dbContext, new NullDomainEventDispatcher(), _dispatcher, _eligibilityEvaluator, UnusedBranchRuleEnforcer.Create(), _nudgeQueue, new PostedCommentRegistry(_dbContext), new FakeChecksRuns(), new FakeChecksRuns(), NullLogger<RepositoryPoller>.Instance);

        // Act
        Result result = await sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        _dispatcher.DispatchedEvents.OfType<ProviderPullRequestClosed>().ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenGetReviewIssuesReturnsEmpty_RaisesNoReviewStatusEvents()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        // StubIssueQueries defaults to empty review issues; IsIssueClosedAsync never called.
        StubIssueProvider provider = new([]);

        // Act
        Result result = await _sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        _dispatcher.DispatchedEvents.OfType<ProviderIssueClosed>().ShouldBeEmpty();
        _dispatcher.DispatchedEvents.OfType<ProviderPullRequestClosed>().ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenProviderReturnsNoIssues_RaisesNoEventsAndUpdatesLastPolledAt()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        StubIssueProvider provider = new([]);

        // Act
        Result result = await _sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        _dispatcher.DispatchedEvents.ShouldBeEmpty();
        repository.LastPolledAt.ShouldBe(Now);
    }

    [Fact]
    public async Task WhenReviewIssuePrIsOpenAndProviderReturnsFeedback_RaisesPullRequestChangesRequested()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        string prUrl = "https://github.com/owner/repo/pull/99";
        DateTimeOffset cutoff = Now.AddHours(-1);
        ReviewIssueInfo reviewIssue = new(IssueNumber: 42, PullRequestUrl: prUrl, FeedbackCutoffAt: cutoff, VerifiedHeadSha: VerifiedHead, ChecksPassed: true, IsPullRequestMarkedReady: false, BranchName: "feat/branch", EnteredReviewAt: DateTimeOffset.UnixEpoch, RebaseConflictAttempts: 0, RebaseConflictAttemptLimit: 2);
        StubIssueQueries issueQueries = new(
            new HashSet<int>(),
            new Dictionary<int, IssueSnapshot>(),
            dispatchCandidateNumbers: null,
            reviewIssues: [reviewIssue]);

        Dictionary<int, Result<bool>> isClosedResults = new()
        {
            [42] = Result<bool>.Ok(false),
        };
        Dictionary<string, Result<PullRequestState>> prStatusResults = new()
        {
            [prUrl] = Result<PullRequestState>.Ok(new PullRequestState.Open(CommitSha.From(VerifiedHead), IsDraft: false)),
        };
        ReviewComment comment = new("Please fix the indentation", "src/Foo.cs", 42);
        Dictionary<string, Result<ReviewFeedback>> feedbackResults = new()
        {
            [prUrl] = Result<ReviewFeedback>.Ok(new ReviewFeedback([comment], OmittedCommentCount: 0, NewestCommentAt: null)),
        };
        StubIssueProvider provider = new(
            [],
            isClosedResults: isClosedResults,
            pullRequestStateResults: prStatusResults,
            reviewFeedbackResults: feedbackResults);
        RepositoryPoller sut = new(issueQueries, _dbContext, new NullDomainEventDispatcher(), _dispatcher, _eligibilityEvaluator, UnusedBranchRuleEnforcer.Create(), _nudgeQueue, new PostedCommentRegistry(_dbContext), new FakeChecksRuns(), new FakeChecksRuns(), NullLogger<RepositoryPoller>.Instance);

        // Act
        Result result = await sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        PullRequestChangesRequested changesRequested = _dispatcher.DispatchedEvents
            .OfType<PullRequestChangesRequested>()
            .ShouldHaveSingleItem();
        changesRequested.ShouldSatisfyAllConditions(
            () => changesRequested.RepositoryId.ShouldBe(repository.Id),
            () => changesRequested.IssueNumber.ShouldBe(42),
            () => changesRequested.Comments.Count.ShouldBe(1),
            () => changesRequested.Comments[0].ShouldBe(comment));
    }

    [Fact]
    public async Task WhenRepositoryHasPostedComments_PassesTheRegistryToTheFeedbackReader()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        _dbContext.Set<PostedComment>().Add(
            PostedComment.Record(repository.Id, PostedCommentKey.Conversation(ProviderCommentId.Create(500).ValueOrThrow()), Now.AddHours(-1)));
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        string prUrl = "https://github.com/owner/repo/pull/99";
        StubIssueQueries issueQueries = new(
            new HashSet<int>(),
            new Dictionary<int, IssueSnapshot>(),
            dispatchCandidateNumbers: null,
            reviewIssues: [new ReviewIssueInfo(IssueNumber: 42, PullRequestUrl: prUrl, FeedbackCutoffAt: Now, VerifiedHeadSha: VerifiedHead, ChecksPassed: true, IsPullRequestMarkedReady: false, BranchName: "feat/42-thing", EnteredReviewAt: Now, RebaseConflictAttempts: 0, RebaseConflictAttemptLimit: 2)]);
        StubIssueProvider provider = new(
            [],
            isClosedResults: new Dictionary<int, Result<bool>> { [42] = Result<bool>.Ok(false) },
            pullRequestStateResults: new Dictionary<string, Result<PullRequestState>>
            {
                [prUrl] = Result<PullRequestState>.Ok(new PullRequestState.Open(CommitSha.From(VerifiedHead), IsDraft: false)),
            });
        RepositoryPoller sut = new(issueQueries, _dbContext, new NullDomainEventDispatcher(), _dispatcher, _eligibilityEvaluator, UnusedBranchRuleEnforcer.Create(), _nudgeQueue, new PostedCommentRegistry(_dbContext), new FakeChecksRuns(), new FakeChecksRuns(), NullLogger<RepositoryPoller>.Instance);

        // Act
        await sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        ProviderComment posted = new(
            ProviderCommentId.Create(500).ValueOrThrow(), "question", "octocat", false, false, Now, null, null, CommentOrigin.Conversation, false);
        provider.LastPostedComments.ShouldNotBeNull().Contains(posted).ShouldBeTrue();
    }

    [Fact]
    public async Task WhenReviewIssuePrIsOpenAndProviderReturnsEmptyFeedback_RaisesNoPullRequestChangesRequested()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        string prUrl = "https://github.com/owner/repo/pull/99";
        ReviewIssueInfo reviewIssue = new(IssueNumber: 42, PullRequestUrl: prUrl, FeedbackCutoffAt: Now, VerifiedHeadSha: VerifiedHead, ChecksPassed: true, IsPullRequestMarkedReady: false, BranchName: "feat/branch", EnteredReviewAt: DateTimeOffset.UnixEpoch, RebaseConflictAttempts: 0, RebaseConflictAttemptLimit: 2);
        StubIssueQueries issueQueries = new(
            new HashSet<int>(),
            new Dictionary<int, IssueSnapshot>(),
            dispatchCandidateNumbers: null,
            reviewIssues: [reviewIssue]);

        Dictionary<int, Result<bool>> isClosedResults = new()
        {
            [42] = Result<bool>.Ok(false),
        };
        Dictionary<string, Result<PullRequestState>> prStatusResults = new()
        {
            [prUrl] = Result<PullRequestState>.Ok(new PullRequestState.Open(CommitSha.From(VerifiedHead), IsDraft: false)),
        };
        Dictionary<string, Result<ReviewFeedback>> feedbackResults = new()
        {
            [prUrl] = Result<ReviewFeedback>.Ok(new ReviewFeedback([], OmittedCommentCount: 0, NewestCommentAt: null)),
        };
        StubIssueProvider provider = new(
            [],
            isClosedResults: isClosedResults,
            pullRequestStateResults: prStatusResults,
            reviewFeedbackResults: feedbackResults);
        RepositoryPoller sut = new(issueQueries, _dbContext, new NullDomainEventDispatcher(), _dispatcher, _eligibilityEvaluator, UnusedBranchRuleEnforcer.Create(), _nudgeQueue, new PostedCommentRegistry(_dbContext), new FakeChecksRuns(), new FakeChecksRuns(), NullLogger<RepositoryPoller>.Instance);

        // Act
        Result result = await sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        _dispatcher.DispatchedEvents.OfType<PullRequestChangesRequested>().ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenGetReviewFeedbackFailsForReviewIssue_SkipsThatIssueAndContinues()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        string prUrl1 = "https://github.com/owner/repo/pull/10";
        string prUrl2 = "https://github.com/owner/repo/pull/20";
        ReviewIssueInfo failingIssue = new(IssueNumber: 10, PullRequestUrl: prUrl1, FeedbackCutoffAt: Now, VerifiedHeadSha: VerifiedHead, ChecksPassed: true, IsPullRequestMarkedReady: false, BranchName: "feat/branch", EnteredReviewAt: DateTimeOffset.UnixEpoch, RebaseConflictAttempts: 0, RebaseConflictAttemptLimit: 2);
        ReviewIssueInfo successIssue = new(IssueNumber: 20, PullRequestUrl: prUrl2, FeedbackCutoffAt: Now, VerifiedHeadSha: VerifiedHead, ChecksPassed: true, IsPullRequestMarkedReady: false, BranchName: "feat/branch", EnteredReviewAt: DateTimeOffset.UnixEpoch, RebaseConflictAttempts: 0, RebaseConflictAttemptLimit: 2);
        StubIssueQueries issueQueries = new(
            new HashSet<int>(),
            new Dictionary<int, IssueSnapshot>(),
            dispatchCandidateNumbers: null,
            reviewIssues: [failingIssue, successIssue]);

        Dictionary<int, Result<bool>> isClosedResults = new()
        {
            [10] = Result<bool>.Ok(false),
            [20] = Result<bool>.Ok(false),
        };
        Dictionary<string, Result<PullRequestState>> prStatusResults = new()
        {
            [prUrl1] = Result<PullRequestState>.Ok(new PullRequestState.Open(CommitSha.From(VerifiedHead), IsDraft: false)),
            [prUrl2] = Result<PullRequestState>.Ok(new PullRequestState.Open(CommitSha.From(VerifiedHead), IsDraft: false)),
        };
        Error feedbackError = new("GitHub.RateLimited", "Rate limited");
        ReviewComment comment = new("Please address this");
        Dictionary<string, Result<ReviewFeedback>> feedbackResults = new()
        {
            [prUrl1] = Result<ReviewFeedback>.Fail(feedbackError),
            [prUrl2] = Result<ReviewFeedback>.Ok(new ReviewFeedback([comment], OmittedCommentCount: 0, NewestCommentAt: null)),
        };
        StubIssueProvider provider = new(
            [],
            isClosedResults: isClosedResults,
            pullRequestStateResults: prStatusResults,
            reviewFeedbackResults: feedbackResults);
        RepositoryPoller sut = new(issueQueries, _dbContext, new NullDomainEventDispatcher(), _dispatcher, _eligibilityEvaluator, UnusedBranchRuleEnforcer.Create(), _nudgeQueue, new PostedCommentRegistry(_dbContext), new FakeChecksRuns(), new FakeChecksRuns(), NullLogger<RepositoryPoller>.Instance);

        // Act
        Result result = await sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        IReadOnlyList<PullRequestChangesRequested> events = _dispatcher.DispatchedEvents
            .OfType<PullRequestChangesRequested>()
            .ToList();
        events.Count.ShouldBe(1);
        events.ShouldContain(e => e.IssueNumber == 20);
        events.ShouldNotContain(e => e.IssueNumber == 10);
    }

    [Fact]
    public async Task WhenFeedbackHasOmittedCountAndNewestCommentAt_EventCarriesBothFields()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        string prUrl = "https://github.com/owner/repo/pull/99";
        DateTimeOffset cutoff = Now.AddHours(-1);
        DateTimeOffset newestCommentAt = Now.AddMinutes(-5);
        ReviewIssueInfo reviewIssue = new(IssueNumber: 42, PullRequestUrl: prUrl, FeedbackCutoffAt: cutoff, VerifiedHeadSha: VerifiedHead, ChecksPassed: true, IsPullRequestMarkedReady: false, BranchName: "feat/branch", EnteredReviewAt: DateTimeOffset.UnixEpoch, RebaseConflictAttempts: 0, RebaseConflictAttemptLimit: 2);
        StubIssueQueries issueQueries = new(
            new HashSet<int>(),
            new Dictionary<int, IssueSnapshot>(),
            dispatchCandidateNumbers: null,
            reviewIssues: [reviewIssue]);

        Dictionary<int, Result<bool>> isClosedResults = new()
        {
            [42] = Result<bool>.Ok(false),
        };
        Dictionary<string, Result<PullRequestState>> prStatusResults = new()
        {
            [prUrl] = Result<PullRequestState>.Ok(new PullRequestState.Open(CommitSha.From(VerifiedHead), IsDraft: false)),
        };
        ReviewComment comment = new("Fix this");
        ReviewFeedback feedback = new([comment], OmittedCommentCount: 12, NewestCommentAt: newestCommentAt);
        Dictionary<string, Result<ReviewFeedback>> feedbackResults = new()
        {
            [prUrl] = Result<ReviewFeedback>.Ok(feedback),
        };
        StubIssueProvider provider = new(
            [],
            isClosedResults: isClosedResults,
            pullRequestStateResults: prStatusResults,
            reviewFeedbackResults: feedbackResults);
        RepositoryPoller sut = new(
            issueQueries,
            _dbContext,
            new NullDomainEventDispatcher(),
            _dispatcher,
            _eligibilityEvaluator,
            UnusedBranchRuleEnforcer.Create(),
            _nudgeQueue,
            new PostedCommentRegistry(_dbContext),
            new FakeChecksRuns(),
            new FakeChecksRuns(),
            NullLogger<RepositoryPoller>.Instance);

        // Act
        Result result = await sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        PullRequestChangesRequested changesRequested = _dispatcher.DispatchedEvents
            .OfType<PullRequestChangesRequested>()
            .ShouldHaveSingleItem();
        changesRequested.ShouldSatisfyAllConditions(
            () => changesRequested.OmittedCommentCount.ShouldBe(12),
            () => changesRequested.NewestCommentAt.ShouldBe(newestCommentAt));
    }

    [Fact]
    public async Task WhenReviewIssuePrIsClosedAndMerged_DoesNotCallGetReviewFeedback()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        string prUrl = "https://github.com/owner/repo/pull/99";
        ReviewIssueInfo reviewIssue = new(IssueNumber: 42, PullRequestUrl: prUrl, FeedbackCutoffAt: Now, VerifiedHeadSha: VerifiedHead, ChecksPassed: true, IsPullRequestMarkedReady: false, BranchName: "feat/branch", EnteredReviewAt: DateTimeOffset.UnixEpoch, RebaseConflictAttempts: 0, RebaseConflictAttemptLimit: 2);
        StubIssueQueries issueQueries = new(
            new HashSet<int>(),
            new Dictionary<int, IssueSnapshot>(),
            dispatchCandidateNumbers: null,
            reviewIssues: [reviewIssue]);

        Dictionary<int, Result<bool>> isClosedResults = new()
        {
            [42] = Result<bool>.Ok(false),
        };
        Dictionary<string, Result<PullRequestState>> prStatusResults = new()
        {
            [prUrl] = Result<PullRequestState>.Ok(new PullRequestState.Merged()),
        };
        // No feedback configured — if called, stub returns empty feedback (not a problem for this test's assertion)
        StubIssueProvider provider = new([], isClosedResults: isClosedResults, pullRequestStateResults: prStatusResults);
        RepositoryPoller sut = new(issueQueries, _dbContext, new NullDomainEventDispatcher(), _dispatcher, _eligibilityEvaluator, UnusedBranchRuleEnforcer.Create(), _nudgeQueue, new PostedCommentRegistry(_dbContext), new FakeChecksRuns(), new FakeChecksRuns(), NullLogger<RepositoryPoller>.Instance);

        // Act
        Result result = await sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        _dispatcher.DispatchedEvents.OfType<PullRequestChangesRequested>().ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenReviewIssueDraftPullRequestIsMergedAndIssueIsOpen_RecordsNothingAndMakesNoProviderWrites()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        string prUrl = "https://github.com/owner/repo/pull/99";
        ReviewIssueInfo reviewIssue = new(IssueNumber: 42, PullRequestUrl: prUrl, FeedbackCutoffAt: Now, VerifiedHeadSha: VerifiedHead, ChecksPassed: true, IsPullRequestMarkedReady: false, BranchName: "feat/branch", EnteredReviewAt: DateTimeOffset.UnixEpoch, RebaseConflictAttempts: 0, RebaseConflictAttemptLimit: 2);
        StubIssueQueries issueQueries = new(
            new HashSet<int>(),
            new Dictionary<int, IssueSnapshot>(),
            dispatchCandidateNumbers: null,
            reviewIssues: [reviewIssue]);
        StubIssueProvider provider = new(
            [],
            isClosedResults: new Dictionary<int, Result<bool>> { [42] = Result<bool>.Ok(false) },
            pullRequestStateResults: new Dictionary<string, Result<PullRequestState>>
            {
                [prUrl] = Result<PullRequestState>.Ok(new PullRequestState.Merged()),
            });
        RepositoryPoller sut = new(issueQueries, _dbContext, new NullDomainEventDispatcher(), _dispatcher, _eligibilityEvaluator, UnusedBranchRuleEnforcer.Create(), _nudgeQueue, new PostedCommentRegistry(_dbContext), new FakeChecksRuns(), new FakeChecksRuns(), NullLogger<RepositoryPoller>.Instance);

        // Act
        await sut.RunReviewPassAsync(repository, provider, issueNumber: null, CancellationToken.None);

        // Assert
        provider.ShouldSatisfyAllConditions(
            () => provider.MarkReadyCalls.ShouldBeEmpty(),
            () => provider.LastPostedComments.ShouldBeNull(),
            () => _dispatcher.DispatchedEvents.ShouldBeEmpty());
    }

    [Fact]
    public async Task WhenZeroDispatchCandidates_MakesNoDependencyProviderCallsAndRaisesNoDependenciesDetectedEvent()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();

        // No dispatch candidates — the dependency pass should be skipped entirely.
        StubIssueQueries issueQueries = new(
            knownNumbers: new HashSet<int> { 42 },
            snapshots: new Dictionary<int, IssueSnapshot>(),
            dispatchCandidateNumbers: new HashSet<int>());

        CountingIssueProvider provider = new();
        RepositoryPoller sut = new(issueQueries, _dbContext, new NullDomainEventDispatcher(), _dispatcher, _eligibilityEvaluator, UnusedBranchRuleEnforcer.Create(), _nudgeQueue, new PostedCommentRegistry(_dbContext), new FakeChecksRuns(), new FakeChecksRuns(), NullLogger<RepositoryPoller>.Instance);

        // Act
        Result result = await sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        provider.GetDependenciesCallCount.ShouldBe(0);
        _dispatcher.DispatchedEvents.OfType<IssueDependenciesDetected>().ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenRepoHasNoTrackedIssues_EligibilityIsStillEvaluated()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        StubIssueProvider provider = new([]);

        // Act
        Result result = await _sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        _eligibilityEvaluator.EvaluateCallCount.ShouldBe(1);
    }

    [Fact]
    public async Task WhenPolling_AndVerdictIsGranted_UsesCheapBranchRulesEvaluationNotWriteProbe()
    {
        // Arrange — Granted verdict is never due for re-probe; poll cycle must use the cheap path.
        MonitoredRepository repository = SeedRepository();
        repository.SetWriteProbeVerdict(new WriteProbeVerdict.Granted { PermissionListVersion = CurrentGitHubVersion });
        StubIssueProvider provider = new([]);

        // Act
        Result result = await _sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        _eligibilityEvaluator.CheapEvaluateCallCount.ShouldBe(1);
        _eligibilityEvaluator.FullEvaluateCallCount.ShouldBe(0);
    }

    [Fact]
    public async Task WhenPolling_AndGrantedVerdictWasCheckedAgainstAnOlderPermissionList_UsesFullEvaluation()
    {
        // Arrange — a verdict persisted before the permission list gained an entry carries no version.
        MonitoredRepository repository = SeedRepository();
        repository.SetWriteProbeVerdict(new WriteProbeVerdict.Granted());
        StubIssueProvider provider = new([]);

        // Act
        Result result = await _sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        _eligibilityEvaluator.FullEvaluateCallCount.ShouldBe(1);
        _eligibilityEvaluator.CheapEvaluateCallCount.ShouldBe(0);
    }

    [Fact]
    public async Task WhenPolling_AndGrantedVerdictWasCheckedAgainstTheGitLabListWithoutMarkdownUpload_UsesFullEvaluation()
    {
        // Arrange — the version the GitLab list had before it required create_markdown_upload.
        MonitoredRepository repository = SeedRepository();
        repository.SetWriteProbeVerdict(new WriteProbeVerdict.Granted { PermissionListVersion = "gitlab-9b6809462d03ef70" });
        StubIssueProvider provider = new([]);

        // Act
        Result result = await _sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        _eligibilityEvaluator.FullEvaluateCallCount.ShouldBe(1);
        _eligibilityEvaluator.CheapEvaluateCallCount.ShouldBe(0);
    }

    [Fact]
    public async Task WhenPolling_AndVerdictIsUnknownWithinCooldown_UsesCheapEvaluation()
    {
        // Arrange — Unknown stamped within the cooldown is not due; use cheap path.
        MonitoredRepository repository = SeedRepository();
        repository.SetWriteProbeVerdict(
            new WriteProbeVerdict.Unknown(Now - (MonitoredRepository.WriteProbeCooldown / 2))
            {
                PermissionListVersion = CurrentGitHubVersion,
            });
        StubIssueProvider provider = new([]);

        // Act
        Result result = await _sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        _eligibilityEvaluator.CheapEvaluateCallCount.ShouldBe(1);
        _eligibilityEvaluator.FullEvaluateCallCount.ShouldBe(0);
    }

    [Fact]
    public async Task WhenPolling_AndVerdictIsDeniedWithinOneHour_UsesCheapEvaluation()
    {
        // Arrange — denied 30 minutes ago: no write probe yet.
        MonitoredRepository repository = SeedRepository();
        repository.SetWriteProbeVerdict(new WriteProbeVerdict.Denied(Now.AddMinutes(-30)) { PermissionListVersion = CurrentGitHubVersion });
        StubIssueProvider provider = new([]);

        // Act
        Result result = await _sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        _eligibilityEvaluator.CheapEvaluateCallCount.ShouldBe(1);
        _eligibilityEvaluator.FullEvaluateCallCount.ShouldBe(0);
    }

    [Fact]
    public async Task WhenPolling_AndVerdictIsDeniedMoreThanOneHourAgo_UsesFullEvaluation()
    {
        // Arrange — denied 61 minutes ago: the token may have gained the permission in place.
        MonitoredRepository repository = SeedRepository();
        repository.SetWriteProbeVerdict(new WriteProbeVerdict.Denied(Now.AddMinutes(-61)) { PermissionListVersion = CurrentGitHubVersion });
        StubIssueProvider provider = new([]);

        // Act
        Result result = await _sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        _eligibilityEvaluator.FullEvaluateCallCount.ShouldBe(1);
        _eligibilityEvaluator.CheapEvaluateCallCount.ShouldBe(0);
    }

    [Fact]
    public async Task WhenPolling_AndVerdictIsUnknownWithNullTimestamp_UsesFullEvaluation()
    {
        // Arrange — Unknown with no prior attempt is always due; use the full write-probe path.
        MonitoredRepository repository = SeedRepository();
        // SeedRepository() creates an Unknown with null LastAttemptedAt — due immediately.
        StubIssueProvider provider = new([]);

        // Act
        Result result = await _sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        _eligibilityEvaluator.FullEvaluateCallCount.ShouldBe(1);
        _eligibilityEvaluator.CheapEvaluateCallCount.ShouldBe(0);
    }

    [Fact]
    public async Task WhenPollRunsTwice_EligibilityIsEvaluatedOnEachCycle()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        StubIssueProvider provider = new([]);

        // Act
        await _sut.PollAsync(repository, provider, Now, CancellationToken.None);
        await _sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        _eligibilityEvaluator.EvaluateCallCount.ShouldBe(2);
    }

    [Fact]
    public async Task WhenEvaluatorSetsEligibleOnRepo_RepoEligibilityReflectsEligible()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        CapturingEligibilityEvaluator evaluator = new(new RepositoryEligibility.Eligible());
        RepositoryPoller sut = new(
            new StubIssueQueries(),
            _dbContext,
            new NullDomainEventDispatcher(),
            _dispatcher,
            evaluator,
            UnusedBranchRuleEnforcer.Create(),
            _nudgeQueue,
            new PostedCommentRegistry(_dbContext),
            new FakeChecksRuns(),
            new FakeChecksRuns(),
            NullLogger<RepositoryPoller>.Instance);
        StubIssueProvider provider = new([]);

        // Act
        Result result = await sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        repository.Eligibility.ShouldBeOfType<RepositoryEligibility.Eligible>();
    }

    [Fact]
    public async Task WhenEvaluatorSetsIneligibleOnRepo_RepoEligibilityReflectsIneligible()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        RepositoryEligibility.Ineligible ineligible = new([EligibilityViolation.AllowDirectPushes()]);
        CapturingEligibilityEvaluator evaluator = new(ineligible);
        RepositoryPoller sut = new(
            new StubIssueQueries(),
            _dbContext,
            new NullDomainEventDispatcher(),
            _dispatcher,
            evaluator,
            UnusedBranchRuleEnforcer.Create(),
            _nudgeQueue,
            new PostedCommentRegistry(_dbContext),
            new FakeChecksRuns(),
            new FakeChecksRuns(),
            NullLogger<RepositoryPoller>.Instance);
        StubIssueProvider provider = new([]);

        // Act
        Result result = await sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        RepositoryEligibility.Ineligible eligibility = repository.Eligibility.ShouldBeOfType<RepositoryEligibility.Ineligible>();
        eligibility.Violations.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task WhenRestingStateIssueAbsentFromNonEmptyFetch_RaisesProviderIssueUntrackedEvent()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();

        // Issue 7 is a resting-state issue that no longer appears in the provider fetch.
        // The fetch is non-empty (issue 8 is still present) so the empty-fetch guard does not trigger.
        ProviderIssue otherIssue = new(
            Number: 8,
            Title: "Other",
            Author: "octocat",
            Url: "https://github.com/owner/repo/issues/8",
            Labels: ["foundry"],
            IssueKindLabel: "feature");
        StubIssueQueries issueQueries = new(
            knownNumbers: new HashSet<int> { 7, 8 },
            snapshots: new Dictionary<int, IssueSnapshot>(),
            dispatchCandidateNumbers: null,
            reviewIssues: null,
            untrackableNumbers: new HashSet<int> { 7 });

        RepositoryPoller sut = new(issueQueries, _dbContext, new NullDomainEventDispatcher(), _dispatcher, _eligibilityEvaluator, UnusedBranchRuleEnforcer.Create(), _nudgeQueue, new PostedCommentRegistry(_dbContext), new FakeChecksRuns(), new FakeChecksRuns(), NullLogger<RepositoryPoller>.Instance);
        StubIssueProvider provider = new([otherIssue]);

        // Act
        Result result = await sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        ProviderIssueUntracked untracked = _dispatcher.DispatchedEvents
            .OfType<ProviderIssueUntracked>()
            .ShouldHaveSingleItem();
        untracked.ShouldSatisfyAllConditions(
            () => untracked.RepositoryId.ShouldBe(repository.Id),
            () => untracked.IssueNumber.ShouldBe(7));
    }

    [Fact]
    public async Task WhenRestingStateIssueStillPresentInFetch_RaisesNoUntrackedEvent()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        ProviderIssue existingIssue = new(
            Number: 7,
            Title: "Existing",
            Author: "octocat",
            Url: "https://github.com/owner/repo/issues/7",
            Labels: ["bug"],
            IssueKindLabel: "bug");
        IssueSnapshot snapshot = new("Existing", ["bug"]);
        StubIssueQueries issueQueries = new(
            knownNumbers: new HashSet<int> { 7 },
            snapshots: new Dictionary<int, IssueSnapshot> { [7] = snapshot },
            dispatchCandidateNumbers: null,
            reviewIssues: null,
            untrackableNumbers: new HashSet<int> { 7 });

        RepositoryPoller sut = new(issueQueries, _dbContext, new NullDomainEventDispatcher(), _dispatcher, _eligibilityEvaluator, UnusedBranchRuleEnforcer.Create(), _nudgeQueue, new PostedCommentRegistry(_dbContext), new FakeChecksRuns(), new FakeChecksRuns(), NullLogger<RepositoryPoller>.Instance);
        StubIssueProvider provider = new([existingIssue]);

        // Act
        Result result = await sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        _dispatcher.DispatchedEvents.OfType<ProviderIssueUntracked>().ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenPreservedStateIssueAbsentFromFetch_RaisesNoUntrackedEvent()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();

        // Issue 42 is absent from fetch but NOT in untrackable numbers (e.g. it is completed/in-progress)
        StubIssueQueries issueQueries = new(
            knownNumbers: new HashSet<int> { 42 },
            snapshots: new Dictionary<int, IssueSnapshot>(),
            dispatchCandidateNumbers: null,
            reviewIssues: null,
            untrackableNumbers: new HashSet<int>());

        RepositoryPoller sut = new(issueQueries, _dbContext, new NullDomainEventDispatcher(), _dispatcher, _eligibilityEvaluator, UnusedBranchRuleEnforcer.Create(), _nudgeQueue, new PostedCommentRegistry(_dbContext), new FakeChecksRuns(), new FakeChecksRuns(), NullLogger<RepositoryPoller>.Instance);
        StubIssueProvider provider = new([]);

        // Act
        Result result = await sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        _dispatcher.DispatchedEvents.OfType<ProviderIssueUntracked>().ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenMultipleRestingStateIssuesAbsentFromNonEmptyFetch_RaisesUntrackedEventForEach()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();

        // Issues 5 and 6 are absent; issue 99 is still present so the empty-fetch guard does not trigger.
        ProviderIssue otherIssue = new(
            Number: 99,
            Title: "Still here",
            Author: "octocat",
            Url: "https://github.com/owner/repo/issues/99",
            Labels: ["foundry"],
            IssueKindLabel: "feature");
        StubIssueQueries issueQueries = new(
            knownNumbers: new HashSet<int> { 5, 6, 99 },
            snapshots: new Dictionary<int, IssueSnapshot>(),
            dispatchCandidateNumbers: null,
            reviewIssues: null,
            untrackableNumbers: new HashSet<int> { 5, 6 });

        RepositoryPoller sut = new(issueQueries, _dbContext, new NullDomainEventDispatcher(), _dispatcher, _eligibilityEvaluator, UnusedBranchRuleEnforcer.Create(), _nudgeQueue, new PostedCommentRegistry(_dbContext), new FakeChecksRuns(), new FakeChecksRuns(), NullLogger<RepositoryPoller>.Instance);
        StubIssueProvider provider = new([otherIssue]);

        // Act
        Result result = await sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        IReadOnlyList<ProviderIssueUntracked> untrackedEvents = _dispatcher.DispatchedEvents
            .OfType<ProviderIssueUntracked>()
            .ToList();
        untrackedEvents.Count.ShouldBe(2);
        untrackedEvents.ShouldContain(e => e.IssueNumber == 5);
        untrackedEvents.ShouldContain(e => e.IssueNumber == 6);
    }

    [Fact]
    public async Task WhenListingIsIncomplete_SkipsUntrackPassAndPollSucceeds()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();

        // Issue 7 is a resting-state issue absent from the incomplete listing; it must NOT be untracked.
        ProviderIssue newIssue = new(
            Number: 99,
            Title: "New",
            Author: "octocat",
            Url: "https://github.com/owner/repo/issues/99",
            Labels: ["foundry"],
            IssueKindLabel: "feature");
        StubIssueQueries issueQueries = new(
            knownNumbers: new HashSet<int> { 7 },
            snapshots: new Dictionary<int, IssueSnapshot>(),
            dispatchCandidateNumbers: null,
            reviewIssues: null,
            untrackableNumbers: new HashSet<int> { 7 });

        RepositoryPoller sut = new(issueQueries, _dbContext, new NullDomainEventDispatcher(), _dispatcher, _eligibilityEvaluator, UnusedBranchRuleEnforcer.Create(), _nudgeQueue, new PostedCommentRegistry(_dbContext), new FakeChecksRuns(), new FakeChecksRuns(), NullLogger<RepositoryPoller>.Instance);
        StubIssueProvider provider = new([newIssue], isComplete: false);

        // Act
        Result result = await sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        _dispatcher.DispatchedEvents.OfType<ProviderIssueUntracked>().ShouldBeEmpty();
        _dispatcher.DispatchedEvents.OfType<IssueDetected>().ShouldHaveSingleItem();
    }

    [Fact]
    public async Task WhenFetchReturnsCompleteEmptyListAndRestingIssuesKnown_UntracksRestingIssues()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();

        // Two resting-state issues are known; the provider returns a complete empty listing —
        // this is a genuine "all labelled issues gone" signal, not a transient blip.
        // A complete empty listing must run the untrack pass (no suppression).
        StubIssueQueries issueQueries = new(
            knownNumbers: new HashSet<int> { 3, 4 },
            snapshots: new Dictionary<int, IssueSnapshot>(),
            dispatchCandidateNumbers: null,
            reviewIssues: null,
            untrackableNumbers: new HashSet<int> { 3, 4 });

        RepositoryPoller sut = new(issueQueries, _dbContext, new NullDomainEventDispatcher(), _dispatcher, _eligibilityEvaluator, UnusedBranchRuleEnforcer.Create(), _nudgeQueue, new PostedCommentRegistry(_dbContext), new FakeChecksRuns(), new FakeChecksRuns(), NullLogger<RepositoryPoller>.Instance);
        StubIssueProvider provider = new([]);

        // Act
        Result result = await sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        IReadOnlyList<ProviderIssueUntracked> untrackedEvents = _dispatcher.DispatchedEvents
            .OfType<ProviderIssueUntracked>()
            .ToList();
        untrackedEvents.Count.ShouldBe(2);
        untrackedEvents.ShouldContain(e => e.IssueNumber == 3);
        untrackedEvents.ShouldContain(e => e.IssueNumber == 4);
    }

    [Fact]
    public async Task WhenListingIsIncomplete_SetsUntrackSuppressedSince()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        StubIssueQueries issueQueries = new(
            knownNumbers: new HashSet<int> { 7 },
            snapshots: new Dictionary<int, IssueSnapshot>(),
            dispatchCandidateNumbers: null,
            reviewIssues: null,
            untrackableNumbers: new HashSet<int> { 7 });

        RepositoryPoller sut = new(issueQueries, _dbContext, new NullDomainEventDispatcher(), _dispatcher, _eligibilityEvaluator, UnusedBranchRuleEnforcer.Create(), _nudgeQueue, new PostedCommentRegistry(_dbContext), new FakeChecksRuns(), new FakeChecksRuns(), NullLogger<RepositoryPoller>.Instance);
        StubIssueProvider provider = new([new ProviderIssue(
            Number: 99, Title: "New", Author: "octocat",
            Url: "https://github.com/owner/repo/issues/99", Labels: [], IssueKindLabel: "feature")],
            isComplete: false);

        // Act
        await sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        repository.UntrackSuppressedSince.ShouldBe(Now);
    }

    [Fact]
    public async Task WhenListingIsIncomplete_LogsWarningOnlyOnFirstTransition()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        CapturingLogger<RepositoryPoller> capturingLogger = new();
        StubIssueQueries issueQueries = new(
            knownNumbers: new HashSet<int> { 7 },
            snapshots: new Dictionary<int, IssueSnapshot>(),
            dispatchCandidateNumbers: null,
            reviewIssues: null,
            untrackableNumbers: new HashSet<int> { 7 });

        RepositoryPoller sut = new(
            issueQueries,
            _dbContext,
            new NullDomainEventDispatcher(),
            _dispatcher,
            _eligibilityEvaluator,
            UnusedBranchRuleEnforcer.Create(),
            _nudgeQueue,
            new PostedCommentRegistry(_dbContext),
            new FakeChecksRuns(),
            new FakeChecksRuns(),
            capturingLogger);

        StubIssueProvider incompleteProvider = new([], isComplete: false);

        // Act — poll three times with incomplete listings
        await sut.PollAsync(repository, incompleteProvider, Now, CancellationToken.None);
        await sut.PollAsync(repository, incompleteProvider, Now.AddMinutes(1), CancellationToken.None);
        await sut.PollAsync(repository, incompleteProvider, Now.AddMinutes(2), CancellationToken.None);

        // Assert — warning logged exactly once (on null→set transition only)
        capturingLogger.WarningCount.ShouldBe(1);
    }

    [Fact]
    public async Task WhenCompleteListingFollowsIncomplete_ClearsUntrackSuppression()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        StubIssueQueries issueQueries = new(
            knownNumbers: new HashSet<int> { 7 },
            snapshots: new Dictionary<int, IssueSnapshot>(),
            dispatchCandidateNumbers: null,
            reviewIssues: null,
            untrackableNumbers: new HashSet<int> { 7 });

        RepositoryPoller sut = new(
            issueQueries,
            _dbContext,
            new NullDomainEventDispatcher(),
            _dispatcher,
            _eligibilityEvaluator,
            UnusedBranchRuleEnforcer.Create(),
            _nudgeQueue,
            new PostedCommentRegistry(_dbContext),
            new FakeChecksRuns(),
            new FakeChecksRuns(),
            NullLogger<RepositoryPoller>.Instance);

        StubIssueProvider incompleteProvider = new([], isComplete: false);
        StubIssueProvider completeProvider = new([new ProviderIssue(
            Number: 7, Title: "Existing", Author: "octocat",
            Url: "https://github.com/owner/repo/issues/7", Labels: [], IssueKindLabel: "feature")]);

        // Act — first poll suppresses; second poll with complete listing clears
        await sut.PollAsync(repository, incompleteProvider, Now, CancellationToken.None);
        repository.UntrackSuppressedSince.ShouldNotBeNull();

        await sut.PollAsync(repository, completeProvider, Now.AddMinutes(5), CancellationToken.None);

        // Assert
        repository.UntrackSuppressedSince.ShouldBeNull();
    }

    [Fact]
    public async Task WhenCompleteListingFollowsIncompleteAndIssueStillAbsent_RaisesProviderIssueUntrackedForAbsentIssue()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        StubIssueQueries issueQueries = new(
            knownNumbers: new HashSet<int> { 7 },
            snapshots: new Dictionary<int, IssueSnapshot>(),
            dispatchCandidateNumbers: null,
            reviewIssues: null,
            untrackableNumbers: new HashSet<int> { 7 });

        RepositoryPoller sut = new(
            issueQueries,
            _dbContext,
            new NullDomainEventDispatcher(),
            _dispatcher,
            _eligibilityEvaluator,
            UnusedBranchRuleEnforcer.Create(),
            _nudgeQueue,
            new PostedCommentRegistry(_dbContext),
            new FakeChecksRuns(),
            new FakeChecksRuns(),
            NullLogger<RepositoryPoller>.Instance);

        StubIssueProvider incompleteProvider = new([], isComplete: false);

        // Complete listing that does NOT include issue #7 — it is genuinely gone.
        StubIssueProvider completeProvider = new([]);

        // Act — poll 1 with incomplete listing: suppresses; poll 2 with complete listing: recovers and untracks
        await sut.PollAsync(repository, incompleteProvider, Now, CancellationToken.None);
        await sut.PollAsync(repository, completeProvider, Now.AddMinutes(5), CancellationToken.None);

        // Assert — the untrack event fires for issue #7 on the recovery poll
        ProviderIssueUntracked untracked = _dispatcher.DispatchedEvents
            .OfType<ProviderIssueUntracked>()
            .ShouldHaveSingleItem();
        untracked.ShouldSatisfyAllConditions(
            () => untracked.RepositoryId.ShouldBe(repository.Id),
            () => untracked.IssueNumber.ShouldBe(7));
    }

    [Fact]
    public async Task WhenCompleteListingFollowsIncompleteAndIssueStillAbsent_ClearsUntrackSuppression()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        StubIssueQueries issueQueries = new(
            knownNumbers: new HashSet<int> { 7 },
            snapshots: new Dictionary<int, IssueSnapshot>(),
            dispatchCandidateNumbers: null,
            reviewIssues: null,
            untrackableNumbers: new HashSet<int> { 7 });

        RepositoryPoller sut = new(
            issueQueries,
            _dbContext,
            new NullDomainEventDispatcher(),
            _dispatcher,
            _eligibilityEvaluator,
            UnusedBranchRuleEnforcer.Create(),
            _nudgeQueue,
            new PostedCommentRegistry(_dbContext),
            new FakeChecksRuns(),
            new FakeChecksRuns(),
            NullLogger<RepositoryPoller>.Instance);

        StubIssueProvider incompleteProvider = new([], isComplete: false);

        // Complete listing that does NOT include issue #7 — it is genuinely gone.
        StubIssueProvider completeProvider = new([]);

        // Act — poll 1 with incomplete listing: suppresses; poll 2 with complete listing: recovers and untracks
        await sut.PollAsync(repository, incompleteProvider, Now, CancellationToken.None);
        repository.UntrackSuppressedSince.ShouldNotBeNull();

        await sut.PollAsync(repository, completeProvider, Now.AddMinutes(5), CancellationToken.None);

        // Assert — suppression is cleared after the recovery poll
        repository.UntrackSuppressedSince.ShouldBeNull();
    }

    private RepositoryPoller PollerWithUnpublishedRuns(params int[] unpublishedRunNumbers)
    {
        StubIssueQueries issueQueries = new(
            knownNumbers: unpublishedRunNumbers.ToHashSet(),
            snapshots: new Dictionary<int, IssueSnapshot>(),
            dispatchCandidateNumbers: null,
            reviewIssues: null,
            untrackableNumbers: null,
            unpublishedRunNumbers: unpublishedRunNumbers.ToHashSet());
        return new RepositoryPoller(issueQueries, _dbContext, new NullDomainEventDispatcher(), _dispatcher, _eligibilityEvaluator, UnusedBranchRuleEnforcer.Create(), _nudgeQueue, new PostedCommentRegistry(_dbContext), new FakeChecksRuns(), new FakeChecksRuns(), NullLogger<RepositoryPoller>.Instance);
    }

    [Fact]
    public async Task WhenUnpublishedRunIssueIsMissingFromCompleteListingAndClosed_RaisesProviderIssueClosed()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        RepositoryPoller sut = PollerWithUnpublishedRuns(7);
        StubIssueProvider provider = new([], isClosedResults: new Dictionary<int, Result<bool>> { [7] = Result<bool>.Ok(true) });

        // Act
        Result<bool> result = await sut.RunListingPassAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.ShouldBeOfType<Result<bool>.Success>().Value.ShouldBeTrue();
        ProviderIssueClosed closed = _dispatcher.DispatchedEvents.OfType<ProviderIssueClosed>().ShouldHaveSingleItem();
        closed.ShouldSatisfyAllConditions(
            () => closed.RepositoryId.ShouldBe(repository.Id),
            () => closed.IssueNumber.ShouldBe(7));
    }

    [Fact]
    public async Task WhenUnpublishedRunIssueIsMissingFromCompleteListingButStillOpen_RaisesNoEvent()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        RepositoryPoller sut = PollerWithUnpublishedRuns(7);
        StubIssueProvider provider = new([], isClosedResults: new Dictionary<int, Result<bool>> { [7] = Result<bool>.Ok(false) });

        // Act
        Result<bool> result = await sut.RunListingPassAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.ShouldBeOfType<Result<bool>.Success>().Value.ShouldBeFalse();
        provider.IsIssueClosedCalls.ShouldBe([7]);
        _dispatcher.DispatchedEvents.OfType<ProviderIssueClosed>().ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenCloseCheckForUnpublishedRunIssueFails_RaisesNoEventAndAsksAgainOnTheNextPass()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        RepositoryPoller sut = PollerWithUnpublishedRuns(7);
        StubIssueProvider provider = new(
            [],
            isClosedResults: new Dictionary<int, Result<bool>>
            {
                [7] = Result<bool>.Fail(new Error("Provider.Unavailable", "down")),
            });

        // Act
        await sut.RunListingPassAsync(repository, provider, Now, CancellationToken.None);
        await sut.RunListingPassAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        provider.IsIssueClosedCalls.ShouldBe([7, 7]);
        _dispatcher.DispatchedEvents.OfType<ProviderIssueClosed>().ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenListingIsIncomplete_MakesNoCloseCheckForUnpublishedRunIssues()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        RepositoryPoller sut = PollerWithUnpublishedRuns(7);
        StubIssueProvider provider = new(
            [],
            isClosedResults: new Dictionary<int, Result<bool>> { [7] = Result<bool>.Ok(true) },
            isComplete: false);

        // Act
        await sut.RunListingPassAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        provider.IsIssueClosedCalls.ShouldBeEmpty();
        _dispatcher.DispatchedEvents.OfType<ProviderIssueClosed>().ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenUnpublishedRunIssueIsPresentInListing_MakesNoCloseCheckForIt()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        RepositoryPoller sut = PollerWithUnpublishedRuns(7);
        ProviderIssue present = new(
            Number: 7,
            Title: "Blocked",
            Author: "octocat",
            Url: "https://github.com/owner/repo/issues/7",
            Labels: ["foundry"],
            IssueKindLabel: "feature");
        StubIssueProvider provider = new([present]);

        // Act
        await sut.RunListingPassAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        provider.IsIssueClosedCalls.ShouldBeEmpty();
        _dispatcher.DispatchedEvents.OfType<ProviderIssueClosed>().ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenReviewFeedbackHoldsCommentsBackByQuietPeriod_SchedulesReviewNudgeAtHeldBackUntil()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        DateTimeOffset heldBackUntil = Now.AddMinutes(2);
        (RepositoryPoller sut, StubIssueProvider provider) = BuildReviewSut(
            new ReviewFeedback([], OmittedCommentCount: 0, NewestCommentAt: null, HeldBackUntil: heldBackUntil));

        // Act
        await sut.RunReviewPassAsync(repository, provider, issueNumber: 42, CancellationToken.None);

        // Assert
        _nudgeQueue.Reader.TryRead(out Nudge nudge).ShouldBeTrue();
        nudge.ShouldBe(new Nudge(new NudgeKey(repository.Id, NudgePass.Review, 42), heldBackUntil));
        _nudgeQueue.Reader.TryRead(out _).ShouldBeFalse();
        _dispatcher.DispatchedEvents.OfType<PullRequestChangesRequested>().ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenReviewFeedbackHoldsNoComments_SchedulesNoNudge()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        (RepositoryPoller sut, StubIssueProvider provider) = BuildReviewSut(
            new ReviewFeedback([new ReviewComment("Please fix")], OmittedCommentCount: 0, NewestCommentAt: Now.AddMinutes(-5)));

        // Act
        await sut.RunReviewPassAsync(repository, provider, issueNumber: 42, CancellationToken.None);

        // Assert
        _nudgeQueue.Reader.TryRead(out _).ShouldBeFalse();
        _dispatcher.DispatchedEvents.OfType<PullRequestChangesRequested>().ShouldHaveSingleItem();
    }

    private const string VerifiedHead = "1f3e5d7c9b0a2e4d6c8b0a1f3e5d7c9b2a4c6e8d";
    private const string MovedHead = "8b6d4f2a0c9e7b5d3f1a8c6e4b2d0f9a7c5e3b1d";

    private static readonly ReviewFeedback NoFeedback = new([], OmittedCommentCount: 0, NewestCommentAt: null);

    private static Result<PullRequestState> OpenAt(string head) =>
        Result<PullRequestState>.Ok(new PullRequestState.Open(CommitSha.From(head), IsDraft: false));

    private static Result<PullRequestState> StateOf(bool isClosed, bool isMerged) =>
        isMerged ? Result<PullRequestState>.Ok(new PullRequestState.Merged())
        : isClosed ? Result<PullRequestState>.Ok(new PullRequestState.Closed())
        : OpenAt(VerifiedHead);

    [Fact]
    public async Task WhenReviewPullRequestHeadMovedWithNoFeedback_RaisesProviderPullRequestHeadMoved()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        (RepositoryPoller sut, StubIssueProvider provider) = BuildReviewSut(
            NoFeedback, verifiedHeadSha: VerifiedHead, pullRequest: OpenAt(MovedHead));

        // Act
        bool changed = await sut.RunReviewPassAsync(repository, provider, issueNumber: 42, CancellationToken.None);

        // Assert
        ProviderPullRequestHeadMoved headMoved = _dispatcher.DispatchedEvents
            .OfType<ProviderPullRequestHeadMoved>()
            .ShouldHaveSingleItem();
        headMoved.ShouldBe(new ProviderPullRequestHeadMoved(repository.Id, 42));
        changed.ShouldBeTrue();
    }

    [Fact]
    public async Task WhenReviewPullRequestHeadIsUnchanged_RaisesNoHeadMoved()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        (RepositoryPoller sut, StubIssueProvider provider) = BuildReviewSut(
            NoFeedback, verifiedHeadSha: VerifiedHead, pullRequest: OpenAt(VerifiedHead));

        // Act
        bool changed = await sut.RunReviewPassAsync(repository, provider, issueNumber: 42, CancellationToken.None);

        // Assert
        _dispatcher.DispatchedEvents.OfType<ProviderPullRequestHeadMoved>().ShouldBeEmpty();
        changed.ShouldBeFalse();
    }

    [Fact]
    public async Task WhenReviewIssueHasNoVerifiedHead_RaisesProviderPullRequestHeadMoved()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        (RepositoryPoller sut, StubIssueProvider provider) = BuildReviewSut(
            NoFeedback, verifiedHeadSha: null, pullRequest: OpenAt(VerifiedHead));

        // Act
        await sut.RunReviewPassAsync(repository, provider, issueNumber: 42, CancellationToken.None);

        // Assert
        _dispatcher.DispatchedEvents.OfType<ProviderPullRequestHeadMoved>().ShouldHaveSingleItem();
    }

    [Theory]
    [InlineData(VerifiedHead)]
    [InlineData(null)]
    public async Task WhenAnOpenPullRequestHasNoValidHead_SkipsTheIssueWithoutReadingFeedback(string? verifiedHeadSha)
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        (RepositoryPoller sut, StubIssueProvider provider) = BuildReviewSut(
            NoFeedback,
            verifiedHeadSha: verifiedHeadSha,
            pullRequest: Result<PullRequestState>.Fail(PullRequestStateErrors.MissingHead()));

        // Act
        await sut.RunReviewPassAsync(repository, provider, issueNumber: 42, CancellationToken.None);

        // Assert
        _dispatcher.DispatchedEvents.ShouldBeEmpty();
        provider.LastPostedComments.ShouldBeNull();
    }

    [Fact]
    public async Task WhenReviewPullRequestHeadMovedWithNewFeedback_RaisesOnlyPullRequestChangesRequested()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        (RepositoryPoller sut, StubIssueProvider provider) = BuildReviewSut(
            new ReviewFeedback([new ReviewComment("Please fix")], OmittedCommentCount: 0, NewestCommentAt: Now.AddMinutes(-5)),
            verifiedHeadSha: VerifiedHead,
            pullRequest: OpenAt(MovedHead));

        // Act
        await sut.RunReviewPassAsync(repository, provider, issueNumber: 42, CancellationToken.None);

        // Assert
        _dispatcher.DispatchedEvents.ShouldSatisfyAllConditions(
            () => _dispatcher.DispatchedEvents.OfType<PullRequestChangesRequested>().ShouldHaveSingleItem(),
            () => _dispatcher.DispatchedEvents.OfType<ProviderPullRequestHeadMoved>().ShouldBeEmpty());
    }

    [Fact]
    public async Task WhenReviewPullRequestHeadMovedWithHeldBackFeedback_RaisesNoHeadMoved()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        (RepositoryPoller sut, StubIssueProvider provider) = BuildReviewSut(
            new ReviewFeedback([], OmittedCommentCount: 0, NewestCommentAt: null, HeldBackUntil: Now.AddMinutes(2)),
            verifiedHeadSha: VerifiedHead,
            pullRequest: OpenAt(MovedHead));

        // Act
        await sut.RunReviewPassAsync(repository, provider, issueNumber: 42, CancellationToken.None);

        // Assert
        _dispatcher.DispatchedEvents.OfType<ProviderPullRequestHeadMoved>().ShouldBeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WhenReviewPullRequestIsClosedOrMerged_RaisesNoHeadMoved(bool isMerged)
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        (RepositoryPoller sut, StubIssueProvider provider) = BuildReviewSut(
            NoFeedback,
            verifiedHeadSha: VerifiedHead,
            pullRequest: StateOf(isClosed: true, isMerged));

        // Act
        await sut.RunReviewPassAsync(repository, provider, issueNumber: 42, CancellationToken.None);

        // Assert
        _dispatcher.DispatchedEvents.OfType<ProviderPullRequestHeadMoved>().ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenNonPassedVerdictReadsGreenOnUnchangedHead_RaisesProviderPullRequestChecksPassed()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        (RepositoryPoller sut, StubIssueProvider provider) = BuildReviewSut(
            NoFeedback,
            verifiedHeadSha: VerifiedHead,
            pullRequest: OpenAt(VerifiedHead),
            checksPassed: false,
            checksResult: Result<Checks>.Ok(new Checks.Green()));

        // Act
        bool changed = await sut.RunReviewPassAsync(repository, provider, issueNumber: 42, CancellationToken.None);

        // Assert
        _dispatcher.DispatchedEvents.ShouldSatisfyAllConditions(
            () => _dispatcher.DispatchedEvents.ShouldHaveSingleItem()
                .ShouldBe(new ProviderPullRequestChecksPassed(repository.Id, 42)),
            () => changed.ShouldBeTrue());
    }

    [Fact]
    public async Task WhenPlanLimitedAndTheChecksRunOfTheUnchangedHeadPassed_RaisesChecksPassedWithoutReadingProviderChecks()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        repository.RecordBranchRulesAvailability(unavailableOnPlan: true, rulesMissing: true);
        FakeChecksRuns checksRuns = new FakeChecksRuns().Finished(repository.Id, VerifiedHead, new ChecksRunResult.Passed());
        (RepositoryPoller sut, StubIssueProvider provider) = BuildReviewSut(
            NoFeedback,
            verifiedHeadSha: VerifiedHead,
            pullRequest: OpenAt(VerifiedHead),
            checksPassed: false,
            checksResult: Result<Checks>.Ok(new Checks.Red([new FailingCheck("build", "failure", null)])),
            checksRuns: checksRuns);

        // Act
        bool changed = await sut.RunReviewPassAsync(repository, provider, issueNumber: 42, CancellationToken.None);

        // Assert
        _dispatcher.DispatchedEvents.ShouldSatisfyAllConditions(
            () => _dispatcher.DispatchedEvents.ShouldHaveSingleItem()
                .ShouldBe(new ProviderPullRequestChecksPassed(repository.Id, 42)),
            () => provider.GetChecksCalls.ShouldBeEmpty(),
            () => changed.ShouldBeFalse());
    }

    [Theory]
    [InlineData("failed")]
    [InlineData("running")]
    [InlineData("absent")]
    public async Task WhenPlanLimitedAndTheChecksRunOfTheUnchangedHeadIsNotPassed_RaisesNothingEvenWhenProviderChecksAreGreen(
        string run)
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        repository.RecordBranchRulesAvailability(unavailableOnPlan: true, rulesMissing: true);
        FakeChecksRuns checksRuns = run switch
        {
            "failed" => new FakeChecksRuns().Finished(repository.Id, VerifiedHead, new ChecksRunResult.Failed(1)),
            "running" => new FakeChecksRuns().With(repository.Id, VerifiedHead, new ChecksRunState.Running(Now)),
            _ => new FakeChecksRuns(),
        };
        (RepositoryPoller sut, StubIssueProvider provider) = BuildReviewSut(
            NoFeedback,
            verifiedHeadSha: VerifiedHead,
            pullRequest: OpenAt(VerifiedHead),
            checksPassed: false,
            checksResult: Result<Checks>.Ok(new Checks.Green()),
            checksRuns: checksRuns);

        // Act
        await sut.RunReviewPassAsync(repository, provider, issueNumber: 42, CancellationToken.None);

        // Assert
        _dispatcher.DispatchedEvents.ShouldSatisfyAllConditions(
            () => _dispatcher.DispatchedEvents.ShouldBeEmpty(),
            () => provider.GetChecksCalls.ShouldBeEmpty(),
            () => checksRuns.FoundCommits.ShouldBe([VerifiedHead]));
    }

    private static Checks NonGreenRead(string kind) => kind switch
    {
        "red" => new Checks.Red([new FailingCheck("build", "failed", null)]),
        "pending" => new Checks.Pending(),
        "unfinished" => new Checks.Unfinished(),
        "none_detected" => new Checks.NoneDetected(),
        "unreadable" => new Checks.Unreadable(),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    [Theory]
    [InlineData("red")]
    [InlineData("pending")]
    [InlineData("unfinished")]
    [InlineData("none_detected")]
    [InlineData("unreadable")]
    public async Task WhenNonPassedVerdictReadsNonGreenOnUnchangedHead_RaisesNoEvent(string kind)
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        (RepositoryPoller sut, StubIssueProvider provider) = BuildReviewSut(
            NoFeedback,
            verifiedHeadSha: VerifiedHead,
            pullRequest: OpenAt(VerifiedHead),
            checksPassed: false,
            checksResult: Result<Checks>.Ok(NonGreenRead(kind)));

        // Act
        bool changed = await sut.RunReviewPassAsync(repository, provider, issueNumber: 42, CancellationToken.None);

        // Assert
        _dispatcher.DispatchedEvents.ShouldSatisfyAllConditions(
            () => provider.GetChecksCalls.ShouldHaveSingleItem(),
            () => _dispatcher.DispatchedEvents.ShouldBeEmpty(),
            () => changed.ShouldBeFalse());
    }

    [Fact]
    public async Task WhenNonPassedVerdictChecksReadFails_RaisesNoEvent()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        (RepositoryPoller sut, StubIssueProvider provider) = BuildReviewSut(
            NoFeedback,
            verifiedHeadSha: VerifiedHead,
            pullRequest: OpenAt(VerifiedHead),
            checksPassed: false,
            checksResult: Result<Checks>.Fail(new Error("Provider.Unavailable", "Checks read failed")));

        // Act
        bool changed = await sut.RunReviewPassAsync(repository, provider, issueNumber: 42, CancellationToken.None);

        // Assert
        _dispatcher.DispatchedEvents.ShouldSatisfyAllConditions(
            () => _dispatcher.DispatchedEvents.ShouldBeEmpty(),
            () => changed.ShouldBeFalse());
    }

    [Fact]
    public async Task WhenPassedVerdictOnUnchangedHead_DoesNotReadChecks()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        (RepositoryPoller sut, StubIssueProvider provider) = BuildReviewSut(
            NoFeedback,
            verifiedHeadSha: VerifiedHead,
            pullRequest: OpenAt(VerifiedHead),
            checksPassed: true,
            checksResult: Result<Checks>.Ok(new Checks.Green()));

        // Act
        await sut.RunReviewPassAsync(repository, provider, issueNumber: 42, CancellationToken.None);

        // Assert
        _dispatcher.DispatchedEvents.ShouldSatisfyAllConditions(
            () => provider.GetChecksCalls.ShouldBeEmpty(),
            () => _dispatcher.DispatchedEvents.ShouldBeEmpty());
    }

    [Fact]
    public async Task WhenNonPassedVerdictHasNewFeedback_RaisesOnlyPullRequestChangesRequestedWithoutReadingChecks()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        (RepositoryPoller sut, StubIssueProvider provider) = BuildReviewSut(
            new ReviewFeedback([new ReviewComment("Please fix")], OmittedCommentCount: 0, NewestCommentAt: Now.AddMinutes(-5)),
            verifiedHeadSha: VerifiedHead,
            pullRequest: OpenAt(VerifiedHead),
            checksPassed: false,
            checksResult: Result<Checks>.Ok(new Checks.Green()));

        // Act
        await sut.RunReviewPassAsync(repository, provider, issueNumber: 42, CancellationToken.None);

        // Assert
        _dispatcher.DispatchedEvents.ShouldSatisfyAllConditions(
            () => provider.GetChecksCalls.ShouldBeEmpty(),
            () => _dispatcher.DispatchedEvents.ShouldHaveSingleItem().ShouldBeOfType<PullRequestChangesRequested>());
    }

    [Fact]
    public async Task WhenNonPassedVerdictHasMovedHead_RaisesOnlyHeadMovedWithoutReadingChecks()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        (RepositoryPoller sut, StubIssueProvider provider) = BuildReviewSut(
            NoFeedback,
            verifiedHeadSha: VerifiedHead,
            pullRequest: OpenAt(MovedHead),
            checksPassed: false,
            checksResult: Result<Checks>.Ok(new Checks.Green()));

        // Act
        await sut.RunReviewPassAsync(repository, provider, issueNumber: 42, CancellationToken.None);

        // Assert
        _dispatcher.DispatchedEvents.ShouldSatisfyAllConditions(
            () => provider.GetChecksCalls.ShouldBeEmpty(),
            () => _dispatcher.DispatchedEvents.ShouldHaveSingleItem().ShouldBeOfType<ProviderPullRequestHeadMoved>());
    }

    [Fact]
    public async Task WhenNonPassedVerdictHasHeldBackFeedback_DoesNotReadChecks()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        (RepositoryPoller sut, StubIssueProvider provider) = BuildReviewSut(
            new ReviewFeedback([], OmittedCommentCount: 0, NewestCommentAt: null, HeldBackUntil: Now.AddMinutes(2)),
            verifiedHeadSha: VerifiedHead,
            pullRequest: OpenAt(VerifiedHead),
            checksPassed: false,
            checksResult: Result<Checks>.Ok(new Checks.Green()));

        // Act
        await sut.RunReviewPassAsync(repository, provider, issueNumber: 42, CancellationToken.None);

        // Assert
        _dispatcher.DispatchedEvents.ShouldSatisfyAllConditions(
            () => provider.GetChecksCalls.ShouldBeEmpty(),
            () => _dispatcher.DispatchedEvents.ShouldBeEmpty());
    }

    private (RepositoryPoller Sut, StubIssueProvider Provider) BuildReviewSut(
        ReviewFeedback feedback,
        string? verifiedHeadSha = VerifiedHead,
        Result<PullRequestState>? pullRequest = null,
        bool checksPassed = true,
        Result<Checks>? checksResult = null,
        FakeChecksRuns? checksRuns = null)
    {
        checksRuns ??= new FakeChecksRuns();
        string prUrl = "https://github.com/owner/repo/pull/99";
        ReviewIssueInfo reviewIssue = new(IssueNumber: 42, PullRequestUrl: prUrl, FeedbackCutoffAt: Now.AddHours(-1), VerifiedHeadSha: verifiedHeadSha, ChecksPassed: checksPassed, IsPullRequestMarkedReady: true, BranchName: "feat/branch", EnteredReviewAt: DateTimeOffset.UnixEpoch, RebaseConflictAttempts: 0, RebaseConflictAttemptLimit: 2);
        StubIssueQueries issueQueries = new(
            new HashSet<int>(),
            new Dictionary<int, IssueSnapshot>(),
            dispatchCandidateNumbers: null,
            reviewIssues: [reviewIssue]);
        StubIssueProvider provider = new(
            [],
            isClosedResults: new Dictionary<int, Result<bool>> { [42] = Result<bool>.Ok(false) },
            pullRequestStateResults: new Dictionary<string, Result<PullRequestState>>
            {
                [prUrl] = pullRequest ?? OpenAt(VerifiedHead),
            },
            reviewFeedbackResults: new Dictionary<string, Result<ReviewFeedback>>
            {
                [prUrl] = Result<ReviewFeedback>.Ok(feedback),
            },
            checksResult: checksResult);
        RepositoryPoller sut = new(issueQueries, _dbContext, new NullDomainEventDispatcher(), _dispatcher, _eligibilityEvaluator, UnusedBranchRuleEnforcer.Create(), _nudgeQueue, new PostedCommentRegistry(_dbContext), checksRuns, checksRuns, NullLogger<RepositoryPoller>.Instance);
        return (sut, provider);
    }

    [Fact]
    public async Task WhenCompleteEmptyListingWithNoKnownIssues_SuppressionNeverEngaged()
    {
        // Arrange — genuine-zero repo: complete listing, no known issues
        MonitoredRepository repository = SeedRepository();
        CapturingLogger<RepositoryPoller> capturingLogger = new();

        RepositoryPoller sut = new(
            new StubIssueQueries(),
            _dbContext,
            new NullDomainEventDispatcher(),
            _dispatcher,
            _eligibilityEvaluator,
            UnusedBranchRuleEnforcer.Create(),
            _nudgeQueue,
            new PostedCommentRegistry(_dbContext),
            new FakeChecksRuns(),
            new FakeChecksRuns(),
            capturingLogger);

        StubIssueProvider completeEmptyProvider = new([]);

        // Act
        await sut.PollAsync(repository, completeEmptyProvider, Now, CancellationToken.None);

        // Assert — suppression never set, no warning ever logged
        repository.UntrackSuppressedSince.ShouldBeNull();
        capturingLogger.WarningCount.ShouldBe(0);
    }

    private const string GitHubPullRequestUrl = "https://github.com/owner/repo/pull/99";
    private const string GitLabMergeRequestUrl = "https://gitlab.com/group/project/-/merge_requests/99";

    private async Task<StubIssueProvider> RunReviewPassAsync(
        MonitoredRepository repository,
        string prUrl,
        bool isDraft,
        bool isMarkedReady,
        Result? markReadyResult = null)
    {
        StubIssueQueries issueQueries = new(
            new HashSet<int>(),
            new Dictionary<int, IssueSnapshot>(),
            dispatchCandidateNumbers: null,
            reviewIssues:
            [
                new ReviewIssueInfo(
                    IssueNumber: 42,
                    PullRequestUrl: prUrl,
                    FeedbackCutoffAt: Now,
                    VerifiedHeadSha: VerifiedHead,
                    ChecksPassed: true,
                    IsPullRequestMarkedReady: isMarkedReady,
                    BranchName: "feat/42-thing",
                    EnteredReviewAt: Now,
                    RebaseConflictAttempts: 0,
                    RebaseConflictAttemptLimit: 2),
            ]);
        StubIssueProvider provider = new(
            [],
            pullRequestStateResults: new Dictionary<string, Result<PullRequestState>>
            {
                [prUrl] = Result<PullRequestState>.Ok(
                    new PullRequestState.Open(CommitSha.From(VerifiedHead), isDraft)),
            },
            markReadyResult: markReadyResult);
        RepositoryPoller sut = new(issueQueries, _dbContext, new NullDomainEventDispatcher(), _dispatcher, _eligibilityEvaluator, UnusedBranchRuleEnforcer.Create(), _nudgeQueue, new PostedCommentRegistry(_dbContext), new FakeChecksRuns(), new FakeChecksRuns(), NullLogger<RepositoryPoller>.Instance);

        await sut.RunReviewPassAsync(repository, provider, issueNumber: null, CancellationToken.None);

        return provider;
    }

    [Theory]
    [InlineData(GitHubPullRequestUrl)]
    [InlineData(GitLabMergeRequestUrl)]
    public async Task WhenReviewIssuePullRequestIsAnUnmarkedDraft_MarksItReadyAndRecordsIt(string prUrl)
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();

        // Act
        StubIssueProvider provider = await RunReviewPassAsync(repository, prUrl, isDraft: true, isMarkedReady: false);

        // Assert
        PullRequestMarkedReady marked = _dispatcher.DispatchedEvents.OfType<PullRequestMarkedReady>().ShouldHaveSingleItem();
        marked.ShouldSatisfyAllConditions(
            () => provider.MarkReadyCalls.ShouldBe([prUrl]),
            () => marked.RepositoryId.ShouldBe(repository.Id),
            () => marked.IssueNumber.ShouldBe(42),
            () => marked.PullRequestUrl.ShouldBe(prUrl));
    }

    [Theory]
    [InlineData(RunPublishingErrors.TransientCode)]
    [InlineData(RunPublishingErrors.PermanentCode)]
    [InlineData(RunPublishingErrors.RejectedCode)]
    public async Task WhenMarkingTheDraftReadyFails_RecordsNothingAndStillReadsFeedback(string code)
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();

        // Act
        StubIssueProvider provider = await RunReviewPassAsync(
            repository,
            GitHubPullRequestUrl,
            isDraft: true,
            isMarkedReady: false,
            markReadyResult: Result.Fail(new Error(code, "GitHub returned an error.")));

        // Assert
        provider.ShouldSatisfyAllConditions(
            () => provider.MarkReadyCalls.ShouldBe([GitHubPullRequestUrl]),
            () => provider.LastPostedComments.ShouldNotBeNull(),
            () => _dispatcher.DispatchedEvents.OfType<PullRequestMarkedReady>().ShouldBeEmpty());
    }

    [Fact]
    public async Task WhenMarkingTheDraftReadyFailedOnTheLastPass_TheNextPassMarksItAgain()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        await RunReviewPassAsync(
            repository,
            GitHubPullRequestUrl,
            isDraft: true,
            isMarkedReady: false,
            markReadyResult: Result.Fail(new Error("RunPublishing.Permanent", "GitHub returned 403.")));

        // Act
        StubIssueProvider provider = await RunReviewPassAsync(
            repository,
            GitHubPullRequestUrl,
            isDraft: true,
            isMarkedReady: false);

        // Assert
        provider.MarkReadyCalls.ShouldBe([GitHubPullRequestUrl]);
        _dispatcher.DispatchedEvents.OfType<PullRequestMarkedReady>().ShouldHaveSingleItem()
            .PullRequestUrl.ShouldBe(GitHubPullRequestUrl);
    }

    [Theory]
    [InlineData(GitHubPullRequestUrl)]
    [InlineData(GitLabMergeRequestUrl)]
    public async Task WhenReviewIssuePullRequestIsAlreadyReadyButUnmarked_RecordsItWithoutCallingTheProvider(string prUrl)
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();

        // Act
        StubIssueProvider provider = await RunReviewPassAsync(repository, prUrl, isDraft: false, isMarkedReady: false);

        // Assert
        provider.MarkReadyCalls.ShouldBeEmpty();
        _dispatcher.DispatchedEvents.OfType<PullRequestMarkedReady>().ShouldHaveSingleItem()
            .PullRequestUrl.ShouldBe(prUrl);
    }

    [Theory]
    [InlineData(GitHubPullRequestUrl, true)]
    [InlineData(GitHubPullRequestUrl, false)]
    [InlineData(GitLabMergeRequestUrl, true)]
    [InlineData(GitLabMergeRequestUrl, false)]
    public async Task WhenReviewIssuePullRequestIsAlreadyMarked_NeitherMarksNorRecordsAgain(string prUrl, bool isDraft)
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();

        // Act
        StubIssueProvider provider = await RunReviewPassAsync(repository, prUrl, isDraft, isMarkedReady: true);

        // Assert
        provider.MarkReadyCalls.ShouldBeEmpty();
        _dispatcher.DispatchedEvents.OfType<PullRequestMarkedReady>().ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenReviewStepPullRequestIsADraft_LeavesItADraft()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        StubIssueQueries issueQueries = new(
            new HashSet<int>(),
            new Dictionary<int, IssueSnapshot>(),
            dispatchCandidateNumbers: null,
            reviewStepIssues: [new ReviewStepIssueInfo(42, GitHubPullRequestUrl)]);
        StubIssueProvider provider = new(
            [],
            pullRequestStateResults: new Dictionary<string, Result<PullRequestState>>
            {
                [GitHubPullRequestUrl] = Result<PullRequestState>.Ok(
                    new PullRequestState.Open(CommitSha.From(VerifiedHead), true)),
            });
        RepositoryPoller sut = new(issueQueries, _dbContext, new NullDomainEventDispatcher(), _dispatcher, _eligibilityEvaluator, UnusedBranchRuleEnforcer.Create(), _nudgeQueue, new PostedCommentRegistry(_dbContext), new FakeChecksRuns(), new FakeChecksRuns(), NullLogger<RepositoryPoller>.Instance);

        // Act
        await sut.RunReviewPassAsync(repository, provider, issueNumber: null, CancellationToken.None);

        // Assert
        provider.MarkReadyCalls.ShouldBeEmpty();
        _dispatcher.DispatchedEvents.OfType<PullRequestMarkedReady>().ShouldBeEmpty();
    }

    private sealed class StubIssueProvider(
        IReadOnlyList<ProviderIssue> issues,
        IReadOnlyDictionary<int, Result<IReadOnlyList<int>>>? dependencyResults = null,
        IReadOnlyDictionary<int, Result<bool>>? isClosedResults = null,
        IReadOnlyDictionary<string, Result<PullRequestState>>? pullRequestStateResults = null,
        IReadOnlyDictionary<string, Result<ReviewFeedback>>? reviewFeedbackResults = null,
        Result<BranchProtection>? branchProtectionResult = null,
        bool isComplete = true,
        Result<Checks>? checksResult = null,
        Result? markReadyResult = null) : IIssueProvider
    {
        public StubIssueProvider() : this([])
        {
        }

        public List<string> MarkReadyCalls { get; } = [];

        public Task<Result> MarkPullRequestReadyAsync(
            RepositorySlug slug,
            string pullRequestUrl,
            CancellationToken cancellationToken)
        {
            MarkReadyCalls.Add(pullRequestUrl);
            return Task.FromResult(markReadyResult ?? Result.Ok());
        }

        public PostedCommentIds? LastPostedComments { get; private set; }

        public List<int> IsIssueClosedCalls { get; } = [];

        public List<string> GetChecksCalls { get; } = [];

        public Task<Result<IssueListing>> GetIssuesAsync(
            RepositorySlug slug,
            CancellationToken cancellationToken)
        {
            return Task.FromResult(Result<IssueListing>.Ok(new IssueListing(issues, IsComplete: isComplete)));
        }

        public Task<Result<IReadOnlyList<int>>> GetDependenciesAsync(
            RepositorySlug slug,
            int issueNumber,
            CancellationToken cancellationToken)
        {
            if (dependencyResults is not null && dependencyResults.TryGetValue(issueNumber, out Result<IReadOnlyList<int>>? result))
            {
                return Task.FromResult(result);
            }

            return Task.FromResult(Result<IReadOnlyList<int>>.Ok([]));
        }

        public Task<Result<bool>> IsIssueClosedAsync(
            RepositorySlug slug,
            int issueNumber,
            CancellationToken cancellationToken)
        {
            IsIssueClosedCalls.Add(issueNumber);

            if (isClosedResults is not null && isClosedResults.TryGetValue(issueNumber, out Result<bool>? result))
            {
                return Task.FromResult(result);
            }

            return Task.FromResult(Result<bool>.Ok(false));
        }

        public Task<Result<PullRequestState>> GetPullRequestStateAsync(
            RepositorySlug slug,
            string pullRequestUrl,
            CancellationToken cancellationToken)
        {
            if (pullRequestStateResults is not null
                && pullRequestStateResults.TryGetValue(pullRequestUrl, out Result<PullRequestState>? result))
            {
                return Task.FromResult(result);
            }

            return Task.FromResult(Result<PullRequestState>.Ok(new PullRequestState.Open(CommitSha.From(VerifiedHead), IsDraft: false)));
        }

        public Task<Result<ReviewFeedback>> GetReviewFeedbackAsync(
            RepositorySlug slug,
            string pullRequestUrl,
            DateTimeOffset since,
            PostedCommentIds postedComments,
            CancellationToken cancellationToken)
        {
            LastPostedComments = postedComments;

            if (reviewFeedbackResults is not null
                && reviewFeedbackResults.TryGetValue(pullRequestUrl, out Result<ReviewFeedback>? result))
            {
                return Task.FromResult(result);
            }

            return Task.FromResult(Result<ReviewFeedback>.Ok(new ReviewFeedback([], OmittedCommentCount: 0, NewestCommentAt: null)));
        }

        public Task<Result<BranchProtection>> GetBranchProtectionAsync(
            RepositorySlug slug,
            CancellationToken cancellationToken)
        {
            return Task.FromResult(
                branchProtectionResult
                ?? Result<BranchProtection>.Ok(new BranchProtection("main", true, true, true)));
        }


        public Task<Result> ApplyBranchRulesAsync(
            RepositorySlug slug,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Result<bool>> CreateBranchAsync(
            RepositorySlug slug,
            string branchName,
            CancellationToken cancellationToken)
        {
            return Task.FromResult(Result<bool>.Ok(true));
        }

        public Task<Result<bool>> DeleteBranchAsync(
            RepositorySlug slug, string branchName, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Result<MergeRequestByBranch>> GetMergeRequestByBranchAsync(
            RepositorySlug slug,
            string branchName,
            CommitSha? publishedHead,
            CancellationToken cancellationToken)
        {
            return Task.FromResult(
                Result<MergeRequestByBranch>.Ok(new MergeRequestByBranch(MergeRequestPresence.None, null)));
        }

        public Task<Result<BranchCommitSummary>> GetBranchCommitSummaryAsync(
            RepositorySlug slug,
            string branchName,
            CancellationToken cancellationToken)
        {
            return Task.FromResult(
                Result<BranchCommitSummary>.Fail(new Error("Provider.NoCommit", "No commit found")));
        }

        public Task<Result<bool>> CanPushAsync(
            RepositorySlug slug,
            CancellationToken cancellationToken)
            => Task.FromResult(Result<bool>.Ok(true));

        public Task<Result<Checks>> GetChecksAsync(
            RepositorySlug slug,
            string pullRequestUrl,
            CancellationToken cancellationToken)
        {
            GetChecksCalls.Add(pullRequestUrl);
            return Task.FromResult(checksResult ?? Result<Checks>.Ok(new Checks.NoneDetected()));
        }
    }

    private sealed class FailingIssueProvider(Error error) : IIssueProvider
    {
        public Task<Result<IssueListing>> GetIssuesAsync(
            RepositorySlug slug,
            CancellationToken cancellationToken)
        {
            return Task.FromResult(Result<IssueListing>.Fail(error));
        }

        public Task<Result<IReadOnlyList<int>>> GetDependenciesAsync(
            RepositorySlug slug,
            int issueNumber,
            CancellationToken cancellationToken)
        {
            return Task.FromResult(Result<IReadOnlyList<int>>.Fail(error));
        }

        public Task<Result<bool>> IsIssueClosedAsync(
            RepositorySlug slug,
            int issueNumber,
            CancellationToken cancellationToken)
        {
            return Task.FromResult(Result<bool>.Fail(error));
        }

        public Task<Result<PullRequestState>> GetPullRequestStateAsync(
            RepositorySlug slug,
            string pullRequestUrl,
            CancellationToken cancellationToken)
        {
            return Task.FromResult(Result<PullRequestState>.Fail(error));
        }

        public Task<Result<ReviewFeedback>> GetReviewFeedbackAsync(
            RepositorySlug slug,
            string pullRequestUrl,
            DateTimeOffset since,
            PostedCommentIds postedComments,
            CancellationToken cancellationToken)
        {
            return Task.FromResult(Result<ReviewFeedback>.Fail(error));
        }

        public Task<Result<BranchProtection>> GetBranchProtectionAsync(
            RepositorySlug slug,
            CancellationToken cancellationToken)
        {
            return Task.FromResult(Result<BranchProtection>.Fail(error));
        }


        public Task<Result> ApplyBranchRulesAsync(
            RepositorySlug slug,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Result<bool>> CreateBranchAsync(
            RepositorySlug slug,
            string branchName,
            CancellationToken cancellationToken)
        {
            return Task.FromResult(Result<bool>.Fail(error));
        }

        public Task<Result<bool>> DeleteBranchAsync(
            RepositorySlug slug, string branchName, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Result<MergeRequestByBranch>> GetMergeRequestByBranchAsync(
            RepositorySlug slug,
            string branchName,
            CommitSha? publishedHead,
            CancellationToken cancellationToken)
        {
            return Task.FromResult(Result<MergeRequestByBranch>.Fail(error));
        }

        public Task<Result<BranchCommitSummary>> GetBranchCommitSummaryAsync(
            RepositorySlug slug,
            string branchName,
            CancellationToken cancellationToken)
        {
            return Task.FromResult(Result<BranchCommitSummary>.Fail(error));
        }

        public Task<Result<bool>> CanPushAsync(
            RepositorySlug slug,
            CancellationToken cancellationToken)
            => Task.FromResult(Result<bool>.Ok(true));

        public Task<Result<Checks>> GetChecksAsync(
            RepositorySlug slug,
            string pullRequestUrl,
            CancellationToken cancellationToken)
            => Task.FromResult(Result<Checks>.Fail(error));
    }

    private sealed class StubIssueQueries : IIssueQueries
    {
        public Task<IReadOnlyList<AwaitingInputIssueInfo>> GetAwaitingInputIssuesAsync(MonitoredRepositoryId repositoryId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<AwaitingInputIssueInfo>>([]);

        private readonly IReadOnlySet<int> _knownNumbers;
        private readonly IReadOnlyDictionary<int, IssueSnapshot> _snapshots;
        private readonly IReadOnlyList<ReviewIssueInfo> _reviewIssues;
        private readonly IReadOnlySet<int> _untrackableNumbers;
        private readonly IReadOnlySet<int> _unpublishedRunNumbers;
        private readonly IReadOnlySet<int> _dispatchCandidateNumbers;
        private readonly IReadOnlyList<ReviewStepIssueInfo> _reviewStepIssues;
        private readonly IReadOnlyList<QueuedRevisionIssueInfo> _queuedRevisions;

        public StubIssueQueries()
            : this(new HashSet<int>(), new Dictionary<int, IssueSnapshot>())
        {
        }

        public StubIssueQueries(IReadOnlySet<int> knownNumbers, IReadOnlyDictionary<int, IssueSnapshot> snapshots)
            : this(knownNumbers, snapshots, dispatchCandidateNumbers: null)
        {
        }

        public StubIssueQueries(
            IReadOnlySet<int> knownNumbers,
            IReadOnlyDictionary<int, IssueSnapshot> snapshots,
            IReadOnlySet<int>? dispatchCandidateNumbers,
            IReadOnlyList<ReviewIssueInfo>? reviewIssues = null,
            IReadOnlySet<int>? untrackableNumbers = null,
            IReadOnlySet<int>? unpublishedRunNumbers = null,
            IReadOnlyList<ReviewStepIssueInfo>? reviewStepIssues = null,
            IReadOnlyList<QueuedRevisionIssueInfo>? queuedRevisions = null)
        {
            _reviewStepIssues = reviewStepIssues ?? [];
            _queuedRevisions = queuedRevisions ?? [];
            _knownNumbers = knownNumbers;
            _snapshots = snapshots;
            _dispatchCandidateNumbers = dispatchCandidateNumbers ?? new HashSet<int>();
            _reviewIssues = reviewIssues ?? [];
            _untrackableNumbers = untrackableNumbers ?? new HashSet<int>();
            _unpublishedRunNumbers = unpublishedRunNumbers ?? new HashSet<int>();
        }

        public Task<IReadOnlySet<int>> GetKnownIssueNumbersAsync(
            MonitoredRepositoryId repositoryId,
            CancellationToken cancellationToken)
        {
            return Task.FromResult(_knownNumbers);
        }

        public Task<IReadOnlyDictionary<int, IssueSnapshot>> GetIssueSnapshotsAsync(
            MonitoredRepositoryId repositoryId,
            IReadOnlySet<int> issueNumbers,
            CancellationToken cancellationToken)
        {
            return Task.FromResult(_snapshots);
        }

        public Task<IReadOnlyList<DependencyEdge>> GetDependencyGraphAsync(
            MonitoredRepositoryId repositoryId,
            CancellationToken cancellationToken)
        {
            return Task.FromResult<IReadOnlyList<DependencyEdge>>([]);
        }

        public Task<IReadOnlyList<ReviewStepIssueInfo>> GetReviewStepIssuesAsync(MonitoredRepositoryId repositoryId, CancellationToken cancellationToken) =>
            Task.FromResult(_reviewStepIssues);


        public Task<IReadOnlyList<QueuedRevisionIssueInfo>> GetQueuedRevisionIssuesAsync(MonitoredRepositoryId repositoryId, CancellationToken cancellationToken) =>

            Task.FromResult(_queuedRevisions);

        public Task<IReadOnlyList<MarkReadyPendingIssueInfo>> GetMarkReadyPendingIssuesAsync(
            MonitoredRepositoryId repositoryId,
            CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<MarkReadyPendingIssueInfo>>([]);

        public Task<IReadOnlyList<ReviewIssueInfo>> GetReviewIssuesAsync(
            MonitoredRepositoryId repositoryId,
            CancellationToken cancellationToken)
        {
            return Task.FromResult(_reviewIssues);
        }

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

        public Task<IReadOnlySet<int>> GetUntrackableIssueNumbersAsync(
            MonitoredRepositoryId repositoryId,
            CancellationToken cancellationToken)
        {
            return Task.FromResult(_untrackableNumbers);
        }

        public Task<IReadOnlySet<int>> GetUnpublishedRunIssueNumbersAsync(
            MonitoredRepositoryId repositoryId,
            CancellationToken cancellationToken)
            => Task.FromResult(_unpublishedRunNumbers);

        public Task<IReadOnlySet<int>> GetDispatchCandidateIssueNumbersAsync(
            MonitoredRepositoryId repositoryId,
            CancellationToken cancellationToken)
        {
            return Task.FromResult(_dispatchCandidateNumbers);
        }

        public Task<IReadOnlyList<IssueSummary>> GetIssueSummariesAsync(
            MonitoredRepositoryId? repositoryId,
            CancellationToken cancellationToken)
        {
            return Task.FromResult<IReadOnlyList<IssueSummary>>([]);
        }

        public Task<IssueSummary?> GetIssueSummaryAsync(IssueId issueId, CancellationToken cancellationToken)
        {
            return Task.FromResult<IssueSummary?>(null);
        }

        public Task<Result<IssueDetail>> GetIssueDetailAsync(IssueId issueId, CancellationToken cancellationToken)
        {
            return Task.FromResult(Result<IssueDetail>.Fail(IssueErrors.NotFound(issueId)));
        }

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

    private sealed class NullDomainEventDispatcher : IDomainEventDispatcher
    {
        public Task DispatchAsync(IEnumerable<IDomainEvent> events, CancellationToken cancellationToken)
        {
            return Task.CompletedTask;
        }
    }

    private sealed class CapturingEligibilityEvaluator(RepositoryEligibility? eligibility = null)
        : IRepositoryEligibilityEvaluator
    {
        private readonly RepositoryEligibility _eligibility = eligibility ?? new RepositoryEligibility.Eligible();

        public int EvaluateCallCount { get; private set; }
        public int FullEvaluateCallCount { get; private set; }
        public int CheapEvaluateCallCount { get; private set; }

        public Task EvaluateFullyAndStoreAsync(
            MonitoredRepository repo,
            DateTimeOffset now,
            CancellationToken cancellationToken)
        {
            EvaluateCallCount++;
            FullEvaluateCallCount++;
            repo.SetEligibility(_eligibility);
            return Task.CompletedTask;
        }

        public Task EvaluateBranchRulesAndStoreAsync(
            MonitoredRepository repo,
            CancellationToken cancellationToken)
        {
            EvaluateCallCount++;
            CheapEvaluateCallCount++;
            repo.SetEligibility(_eligibility);
            return Task.CompletedTask;
        }
    }

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public int WarningCount { get; private set; }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning)
            {
                WarningCount++;
            }
        }
    }
}

