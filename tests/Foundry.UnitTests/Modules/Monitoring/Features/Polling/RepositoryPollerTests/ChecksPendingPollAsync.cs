using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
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
using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Features.Polling.RepositoryPollerTests;

/// <summary>
/// Tests for the checks-pending gate pass (Pass 5) in <see cref="RepositoryPoller.PollAsync"/>.
/// Each test exercises one cell of the decision table: (verdict, elapsed) → event or stay.
/// </summary>
public sealed class ChecksPendingPollAsync : IAsyncDisposable
{
    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;
    private readonly CapturingIntegrationEventDispatcher _dispatcher;
    private readonly NullEligibilityEvaluator _eligibilityEvaluator;

    private static readonly DateTimeOffset EnteredAt = new(2026, 5, 27, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Now = EnteredAt.AddMinutes(10);

    private static RepositorySlug ValidSlug =>
        RepositorySlug.Create("owner/repo").ValueOrThrow();

    public ChecksPendingPollAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        DbContextOptions<FoundryDbContext> options = new DbContextOptionsBuilder<FoundryDbContext>()
            .UseSqlite(_connection)
            .Options;

        _dbContext = new FoundryDbContext(options);
        _dbContext.Database.EnsureCreated();
        _dispatcher = new CapturingIntegrationEventDispatcher();
        _eligibilityEvaluator = new NullEligibilityEvaluator();
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _dbContext.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private MonitoredRepository SeedRepository(bool mergeWhenChecksPass = false)
    {
        MonitoredRepository repository = MonitoredRepository.Create(
            ValidSlug,
            "github.com",
            null,
            mergeWhenChecksPass: mergeWhenChecksPass).ValueOrThrow();
        _dbContext.Set<MonitoredRepository>().Add(repository);
        _dbContext.SaveChanges();
        return repository;
    }

    private RepositoryPoller BuildPoller(IIssuePollQueries issueQueries, FakeChecksRuns? checksRuns = null)
    {
        checksRuns ??= new FakeChecksRuns();
        return new RepositoryPoller(
            issueQueries,
            _dbContext,
            new NullDomainEventDispatcher(),
            _dispatcher,
            _eligibilityEvaluator,
            UnusedBranchRuleEnforcer.Create(),
            new WebhookNudgeQueue(NullLogger<WebhookNudgeQueue>.Instance),
            new PostedCommentRegistry(_dbContext),
            checksRuns,
            checksRuns,
            NullLogger<RepositoryPoller>.Instance);
    }

    private static ChecksPendingIssueInfo BuildChecksPendingIssue(
        int issueNumber = 42,
        string pullRequestUrl = "https://github.com/owner/repo/pull/99",
        DateTimeOffset? enteredChecksPendingAt = null,
        DateTimeOffset? feedbackCutoffAt = null)
    {
        return new ChecksPendingIssueInfo(
            IssueNumber: issueNumber,
            PullRequestUrl: pullRequestUrl,
            EnteredChecksPendingAt: enteredChecksPendingAt ?? EnteredAt,
            FeedbackCutoffAt: feedbackCutoffAt ?? Now.AddDays(7),
            BranchName: "feat/42-branch");
    }

    // --- Owed checks retry: a fix run that pushed nothing retries the red head's failing CI jobs once ---

    private const string RedHead = "4f2c9e1a7b3d5f6e8a0c2b4d6f8e0a1c3b5d7f9e";
    private const string MovedHead = "9a8b7c6d5e4f3a2b1c0d9e8f7a6b5c4d3e2f1a0b";

    private static readonly FailingCheck BuildCheck = new("build", "failure", "https://github.com/owner/repo/actions/runs/1/job/11");
    private static readonly FailingCheck TestCheck = new("test", "failure", "https://github.com/owner/repo/actions/runs/1/job/12");

    private static ChecksPendingIssueInfo OwingRetry(DateTimeOffset? checksRetriedAt = null) =>
        BuildChecksPendingIssue() with
        {
            OwedChecksRetryHeadSha = RedHead,
            ChecksRetriedAt = checksRetriedAt,
            ChecksFixBudgetSpent = true,
        };

    private static StubIssueProvider RetryProvider(
        ChecksPendingIssueInfo issue,
        Checks checks,
        string headSha = RedHead,
        IReadOnlyDictionary<string, long>? jobIds = null,
        IReadOnlyDictionary<long, Result>? retryResults = null) =>
        new(
            checksResults: new Dictionary<string, Result<Checks>> { [issue.PullRequestUrl] = Result<Checks>.Ok(checks) },
            pullRequestStateResults: new Dictionary<string, Result<PullRequestState>>
            {
                [issue.PullRequestUrl] = Result<PullRequestState>.Ok(
                    new PullRequestState.Open(CommitSha.From(headSha), IsDraft: false)),
            },
            ciJobIdsByCheckName: jobIds ?? new Dictionary<string, long> { ["build"] = 11, ["test"] = 12 },
            retryResults: retryResults);

    [Fact]
    public async Task WhenRetryIsOwedAndRedOnItsHead_RetriesEveryFailingJob()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        ChecksPendingIssueInfo issue = OwingRetry();
        StubIssueProvider provider = RetryProvider(issue, new Checks.Red([BuildCheck, TestCheck]));
        RepositoryPoller sut = BuildPoller(new StubChecksPendingIssueQueries([issue]));

        // Act
        await sut.RunChecksPassAsync(repository, provider, issueNumber: null, Now, CancellationToken.None);

        // Assert
        provider.RetriedJobIds.ShouldBe([11L, 12L]);
    }

    [Fact]
    public async Task WhenEveryFailingJobIsRetried_RecordsChecksRetriedInsteadOfAVerdict()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        ChecksPendingIssueInfo issue = OwingRetry();
        StubIssueProvider provider = RetryProvider(issue, new Checks.Red([BuildCheck, TestCheck]));
        RepositoryPoller sut = BuildPoller(new StubChecksPendingIssueQueries([issue]));

        // Act
        await sut.RunChecksPassAsync(repository, provider, issueNumber: null, Now, CancellationToken.None);
        await _dbContext.SaveChangesAsync(CancellationToken.None);

        // Assert
        ChecksRetried retried = _dispatcher.DispatchedEvents.OfType<ChecksRetried>().ShouldHaveSingleItem();
        retried.ShouldSatisfyAllConditions(
            () => retried.IssueNumber.ShouldBe(42),
            () => retried.HeadSha.ShouldBe(RedHead),
            () => retried.RetriedAt.ShouldBe(Now),
            () => _dispatcher.DispatchedEvents.OfType<ChecksVerdictResolved>().ShouldBeEmpty());
    }

    [Fact]
    public async Task WhenAFailingCheckIsNotACiJob_RetriesNothingAndResolvesTheVerdict()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        ChecksPendingIssueInfo issue = OwingRetry();
        StubIssueProvider provider = RetryProvider(
            issue,
            new Checks.Red([BuildCheck, TestCheck]),
            jobIds: new Dictionary<string, long> { ["build"] = 11 });
        RepositoryPoller sut = BuildPoller(new StubChecksPendingIssueQueries([issue]));

        // Act
        await sut.RunChecksPassAsync(repository, provider, issueNumber: null, Now, CancellationToken.None);
        await _dbContext.SaveChangesAsync(CancellationToken.None);

        // Assert
        provider.ShouldSatisfyAllConditions(
            () => provider.RetriedJobIds.ShouldBeEmpty(),
            () => _dispatcher.DispatchedEvents.OfType<ChecksRetried>().ShouldBeEmpty(),
            () => _dispatcher.DispatchedEvents.OfType<ChecksVerdictResolved>().ShouldHaveSingleItem()
                .Outcome.ShouldBe("still_failing"));
    }

    [Fact]
    public async Task WhenTheProviderRefusesARetry_ResolvesTheVerdict()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        ChecksPendingIssueInfo issue = OwingRetry();
        StubIssueProvider provider = RetryProvider(
            issue,
            new Checks.Red([BuildCheck]),
            retryResults: new Dictionary<long, Result> { [11] = Result.Fail(CiJobRetryErrors.Refused(11, 403)) });
        RepositoryPoller sut = BuildPoller(new StubChecksPendingIssueQueries([issue]));

        // Act
        await sut.RunChecksPassAsync(repository, provider, issueNumber: null, Now, CancellationToken.None);
        await _dbContext.SaveChangesAsync(CancellationToken.None);

        // Assert
        provider.ShouldSatisfyAllConditions(
            () => _dispatcher.DispatchedEvents.OfType<ChecksRetried>().ShouldBeEmpty(),
            () => _dispatcher.DispatchedEvents.OfType<ChecksVerdictResolved>().ShouldHaveSingleItem()
                .Outcome.ShouldBe("still_failing"));
    }

    [Fact]
    public async Task WhenAFailingCheckNeverRanItsScript_RetriesNothing()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        ChecksPendingIssueInfo issue = OwingRetry();
        FailingCheck runnerFault = BuildCheck with { IsInfrastructureFailure = true };
        StubIssueProvider provider = RetryProvider(issue, new Checks.Red([runnerFault, TestCheck]));
        RepositoryPoller sut = BuildPoller(new StubChecksPendingIssueQueries([issue]));

        // Act
        await sut.RunChecksPassAsync(repository, provider, issueNumber: null, Now, CancellationToken.None);
        await _dbContext.SaveChangesAsync(CancellationToken.None);

        // Assert
        provider.ShouldSatisfyAllConditions(
            () => provider.RetriedJobIds.ShouldBeEmpty(),
            () => _dispatcher.DispatchedEvents.OfType<ChecksVerdictResolved>().ShouldHaveSingleItem());
    }

    [Fact]
    public async Task WhenTheHeadMovedOffTheOwedHead_RetriesNothingAndResolvesTheVerdict()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        ChecksPendingIssueInfo issue = OwingRetry();
        StubIssueProvider provider = RetryProvider(issue, new Checks.Red([BuildCheck]), headSha: MovedHead);
        RepositoryPoller sut = BuildPoller(new StubChecksPendingIssueQueries([issue]));

        // Act
        await sut.RunChecksPassAsync(repository, provider, issueNumber: null, Now, CancellationToken.None);
        await _dbContext.SaveChangesAsync(CancellationToken.None);

        // Assert
        provider.ShouldSatisfyAllConditions(
            () => provider.RetriedJobIds.ShouldBeEmpty(),
            () => _dispatcher.DispatchedEvents.OfType<ChecksVerdictResolved>().ShouldHaveSingleItem()
                .HeadSha.ShouldBe(MovedHead));
    }

    [Fact]
    public async Task WhenNoRetryIsOwedAndTheFixBudgetIsSpent_RetriesNothing()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        ChecksPendingIssueInfo issue = BuildChecksPendingIssue() with { ChecksFixBudgetSpent = true };
        StubIssueProvider provider = RetryProvider(issue, new Checks.Red([BuildCheck]));
        RepositoryPoller sut = BuildPoller(new StubChecksPendingIssueQueries([issue]));

        // Act
        await sut.RunChecksPassAsync(repository, provider, issueNumber: null, Now, CancellationToken.None);

        // Assert
        provider.RetriedJobIds.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenRetriedChecksReadRedWithinTheGraceWindowBeforeReadingPending_StaysInTheGate()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        ChecksPendingIssueInfo issue = BuildChecksPendingIssue() with
        {
            ChecksRetriedAt = Now - RepositoryPoller.ChecksNoneGraceWindow + TimeSpan.FromSeconds(1),
        };
        StubIssueProvider provider = RetryProvider(issue, new Checks.Red([BuildCheck]));
        RepositoryPoller sut = BuildPoller(new StubChecksPendingIssueQueries([issue]));

        // Act
        await sut.RunChecksPassAsync(repository, provider, issueNumber: null, Now, CancellationToken.None);
        await _dbContext.SaveChangesAsync(CancellationToken.None);

        // Assert
        _dispatcher.DispatchedEvents.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenRetriedChecksStillReadRedAtTheGraceWindow_ResolvesTheVerdict()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        ChecksPendingIssueInfo issue = BuildChecksPendingIssue() with
        {
            ChecksRetriedAt = EnteredAt,
            FixChecksRetryHeadSha = RedHead,
        };
        StubIssueProvider provider = RetryProvider(issue, new Checks.Red([BuildCheck]));
        RepositoryPoller sut = BuildPoller(new StubChecksPendingIssueQueries([issue]));

        // Act
        await sut.RunChecksPassAsync(
            repository,
            provider,
            issueNumber: null,
            EnteredAt + RepositoryPoller.ChecksNoneGraceWindow,
            CancellationToken.None);
        await _dbContext.SaveChangesAsync(CancellationToken.None);

        // Assert
        _dispatcher.DispatchedEvents.OfType<ChecksVerdictResolved>().ShouldHaveSingleItem()
            .Outcome.ShouldBe("still_failing");
    }

    [Fact]
    public async Task WhenRetriedChecksReadPending_RecordsThatTheyRestarted()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        ChecksPendingIssueInfo issue = BuildChecksPendingIssue() with { ChecksRetriedAt = EnteredAt };
        StubIssueProvider provider = RetryProvider(issue, new Checks.Pending());
        RepositoryPoller sut = BuildPoller(new StubChecksPendingIssueQueries([issue]));

        // Act
        await sut.RunChecksPassAsync(repository, provider, issueNumber: null, Now, CancellationToken.None);
        await _dbContext.SaveChangesAsync(CancellationToken.None);

        // Assert
        _dispatcher.DispatchedEvents.OfType<ChecksRetryRestarted>().ShouldHaveSingleItem().IssueNumber.ShouldBe(42);
    }

    [Fact]
    public async Task WhenRetriedChecksReadGreen_ResolvesPassed()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        ChecksPendingIssueInfo issue = BuildChecksPendingIssue() with { ChecksRetriedAt = EnteredAt };
        StubIssueProvider provider = RetryProvider(issue, new Checks.Green());
        RepositoryPoller sut = BuildPoller(new StubChecksPendingIssueQueries([issue]));

        // Act
        await sut.RunChecksPassAsync(repository, provider, issueNumber: null, Now, CancellationToken.None);
        await _dbContext.SaveChangesAsync(CancellationToken.None);

        // Assert
        _dispatcher.DispatchedEvents.OfType<ChecksVerdictResolved>().ShouldHaveSingleItem()
            .Outcome.ShouldBe("passed");
    }

    // --- Infrastructure checks retry: a red verdict of only infrastructure failures retries its CI jobs once per head ---

    private static readonly FailingCheck GitHubRunnerFault = new(
        "build", "CANCELLED", "https://github.com/owner/repo/actions/runs/1/job/11", IsInfrastructureFailure: true);

    private static readonly FailingCheck GitLabRunnerFault = new(
        "test", "unknown_failure", "https://gitlab.com/owner/repo/-/jobs/12", IsInfrastructureFailure: true);

    public static TheoryData<string> RunnerFaults => ["github", "gitlab"];

    private static FailingCheck RunnerFault(string provider) =>
        provider == "github" ? GitHubRunnerFault : GitLabRunnerFault;

    [Theory]
    [MemberData(nameof(RunnerFaults))]
    public async Task WhenEveryFailingCheckIsAnInfrastructureFailure_RetriesItsJobInsteadOfAVerdict(string providerName)
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        ChecksPendingIssueInfo issue = BuildChecksPendingIssue();
        FailingCheck runnerFault = RunnerFault(providerName);
        StubIssueProvider provider = RetryProvider(issue, new Checks.Red([runnerFault]));
        RepositoryPoller sut = BuildPoller(new StubChecksPendingIssueQueries([issue]));

        // Act
        await sut.RunChecksPassAsync(repository, provider, issueNumber: null, Now, CancellationToken.None);
        await _dbContext.SaveChangesAsync(CancellationToken.None);

        // Assert
        ChecksInfrastructureRetried retried = _dispatcher.DispatchedEvents
            .OfType<ChecksInfrastructureRetried>()
            .ShouldHaveSingleItem();
        retried.ShouldSatisfyAllConditions(
            () => provider.RetriedJobIds.ShouldBe([runnerFault == GitHubRunnerFault ? 11L : 12L]),
            () => retried.RepositoryId.ShouldBe(repository.Id),
            () => retried.IssueNumber.ShouldBe(42),
            () => retried.HeadSha.ShouldBe(RedHead),
            () => retried.RetriedAt.ShouldBe(Now),
            () => _dispatcher.DispatchedEvents.OfType<ChecksVerdictResolved>().ShouldBeEmpty(),
            () => _dispatcher.DispatchedEvents.OfType<ChecksRetried>().ShouldBeEmpty());
    }

    [Fact]
    public async Task WhenEveryFailingCheckIsAnInfrastructureFailure_RetriesEveryFailingJob()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        ChecksPendingIssueInfo issue = BuildChecksPendingIssue();
        StubIssueProvider provider = RetryProvider(issue, new Checks.Red([GitHubRunnerFault, GitLabRunnerFault]));
        RepositoryPoller sut = BuildPoller(new StubChecksPendingIssueQueries([issue]));

        // Act
        await sut.RunChecksPassAsync(repository, provider, issueNumber: null, Now, CancellationToken.None);

        // Assert
        provider.RetriedJobIds.ShouldBe([11L, 12L]);
    }

    [Fact]
    public async Task WhenTheInfrastructureRetryIsSpentOnTheHead_ResolvesInfrastructureFailedWithoutRetrying()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        ChecksPendingIssueInfo issue = BuildChecksPendingIssue() with { InfrastructureChecksRetryHeadSha = RedHead };
        StubIssueProvider provider = RetryProvider(issue, new Checks.Red([GitLabRunnerFault]));
        RepositoryPoller sut = BuildPoller(new StubChecksPendingIssueQueries([issue]));

        // Act
        await sut.RunChecksPassAsync(repository, provider, issueNumber: null, Now, CancellationToken.None);
        await _dbContext.SaveChangesAsync(CancellationToken.None);

        // Assert
        provider.ShouldSatisfyAllConditions(
            () => provider.RetriedJobIds.ShouldBeEmpty(),
            () => _dispatcher.DispatchedEvents.OfType<ChecksInfrastructureRetried>().ShouldBeEmpty(),
            () => _dispatcher.DispatchedEvents.OfType<ChecksVerdictResolved>().ShouldHaveSingleItem()
                .Outcome.ShouldBe("infrastructure_failed"));
    }

    [Fact]
    public async Task WhenTheInfrastructureRetryWasSpentOnAnEarlierHead_RetriesTheNewHeadOnce()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        ChecksPendingIssueInfo issue = BuildChecksPendingIssue() with { InfrastructureChecksRetryHeadSha = RedHead };
        StubIssueProvider provider = RetryProvider(issue, new Checks.Red([GitLabRunnerFault]), headSha: MovedHead);
        RepositoryPoller sut = BuildPoller(new StubChecksPendingIssueQueries([issue]));

        // Act
        await sut.RunChecksPassAsync(repository, provider, issueNumber: null, Now, CancellationToken.None);
        await _dbContext.SaveChangesAsync(CancellationToken.None);

        // Assert
        _dispatcher.DispatchedEvents.OfType<ChecksInfrastructureRetried>().ShouldHaveSingleItem()
            .HeadSha.ShouldBe(MovedHead);
    }

    [Fact]
    public async Task WhenAnInfrastructureFailedCheckIsNotACiJob_RetriesNothingAndResolvesInfrastructureFailed()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        ChecksPendingIssueInfo issue = BuildChecksPendingIssue();
        StubIssueProvider provider = RetryProvider(
            issue,
            new Checks.Red([GitHubRunnerFault, GitLabRunnerFault]),
            jobIds: new Dictionary<string, long> { ["build"] = 11 });
        RepositoryPoller sut = BuildPoller(new StubChecksPendingIssueQueries([issue]));

        // Act
        await sut.RunChecksPassAsync(repository, provider, issueNumber: null, Now, CancellationToken.None);
        await _dbContext.SaveChangesAsync(CancellationToken.None);

        // Assert
        provider.ShouldSatisfyAllConditions(
            () => provider.RetriedJobIds.ShouldBeEmpty(),
            () => _dispatcher.DispatchedEvents.OfType<ChecksInfrastructureRetried>().ShouldBeEmpty(),
            () => _dispatcher.DispatchedEvents.OfType<ChecksVerdictResolved>().ShouldHaveSingleItem()
                .Outcome.ShouldBe("infrastructure_failed"));
    }

    [Fact]
    public async Task WhenTheProviderRefusesAnInfrastructureRetry_ResolvesInfrastructureFailed()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        ChecksPendingIssueInfo issue = BuildChecksPendingIssue();
        StubIssueProvider provider = RetryProvider(
            issue,
            new Checks.Red([GitLabRunnerFault]),
            retryResults: new Dictionary<long, Result> { [12] = Result.Fail(CiJobRetryErrors.Refused(12, 403)) });
        RepositoryPoller sut = BuildPoller(new StubChecksPendingIssueQueries([issue]));

        // Act
        await sut.RunChecksPassAsync(repository, provider, issueNumber: null, Now, CancellationToken.None);
        await _dbContext.SaveChangesAsync(CancellationToken.None);

        // Assert
        provider.ShouldSatisfyAllConditions(
            () => _dispatcher.DispatchedEvents.OfType<ChecksInfrastructureRetried>().ShouldBeEmpty(),
            () => _dispatcher.DispatchedEvents.OfType<ChecksVerdictResolved>().ShouldHaveSingleItem()
                .Outcome.ShouldBe("infrastructure_failed"));
    }

    [Fact]
    public async Task WhenARedVerdictMixesInfrastructureAndFixableFailures_RerunsEveryJobBeforeAFixNotAsAnInfrastructureRetry()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        ChecksPendingIssueInfo issue = BuildChecksPendingIssue();
        StubIssueProvider provider = RetryProvider(issue, new Checks.Red([GitHubRunnerFault, TestCheck]));
        RepositoryPoller sut = BuildPoller(new StubChecksPendingIssueQueries([issue]));

        // Act
        await sut.RunChecksPassAsync(repository, provider, issueNumber: null, Now, CancellationToken.None);
        await _dbContext.SaveChangesAsync(CancellationToken.None);

        // Assert
        provider.ShouldSatisfyAllConditions(
            () => provider.RetriedJobIds.ShouldBe([11L, 12L]),
            () => _dispatcher.DispatchedEvents.OfType<ChecksInfrastructureRetried>().ShouldBeEmpty(),
            () => _dispatcher.DispatchedEvents.OfType<ChecksRetriedBeforeFix>().ShouldHaveSingleItem(),
            () => _dispatcher.DispatchedEvents.OfType<ChecksVerdictResolved>().ShouldBeEmpty());
    }

    [Fact]
    public async Task WhenInfrastructureRetriedChecksReadRedBeforeReadingPending_StaysInTheGate()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        ChecksPendingIssueInfo issue = BuildChecksPendingIssue() with
        {
            InfrastructureChecksRetryHeadSha = RedHead,
            ChecksRetriedAt = Now - RepositoryPoller.ChecksNoneGraceWindow + TimeSpan.FromSeconds(1),
        };
        StubIssueProvider provider = RetryProvider(issue, new Checks.Red([GitLabRunnerFault]));
        RepositoryPoller sut = BuildPoller(new StubChecksPendingIssueQueries([issue]));

        // Act
        await sut.RunChecksPassAsync(repository, provider, issueNumber: null, Now, CancellationToken.None);
        await _dbContext.SaveChangesAsync(CancellationToken.None);

        // Assert
        provider.ShouldSatisfyAllConditions(
            () => provider.RetriedJobIds.ShouldBeEmpty(),
            () => _dispatcher.DispatchedEvents.ShouldBeEmpty());
    }

    [Fact]
    public async Task WhenInfrastructureRetriedChecksReadRedWithAFixableFailure_RerunsThemOnceBeforeAFix()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        ChecksPendingIssueInfo issue = BuildChecksPendingIssue() with { InfrastructureChecksRetryHeadSha = RedHead };
        StubIssueProvider provider = RetryProvider(issue, new Checks.Red([TestCheck]));
        RepositoryPoller sut = BuildPoller(new StubChecksPendingIssueQueries([issue]));

        // Act
        await sut.RunChecksPassAsync(repository, provider, issueNumber: null, Now, CancellationToken.None);
        await _dbContext.SaveChangesAsync(CancellationToken.None);

        // Assert
        _dispatcher.DispatchedEvents.ShouldSatisfyAllConditions(
            () => _dispatcher.DispatchedEvents.OfType<ChecksRetriedBeforeFix>().ShouldHaveSingleItem(),
            () => _dispatcher.DispatchedEvents.OfType<ChecksVerdictResolved>().ShouldBeEmpty());
    }

    [Fact]
    public async Task WhenInfrastructureAndBeforeFixRerunsAreSpentAndChecksReadRedWithAFixableFailure_ResolvesStillFailing()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        ChecksPendingIssueInfo issue = BuildChecksPendingIssue() with
        {
            InfrastructureChecksRetryHeadSha = RedHead,
            FixChecksRetryHeadSha = RedHead,
        };
        StubIssueProvider provider = RetryProvider(issue, new Checks.Red([TestCheck]));
        RepositoryPoller sut = BuildPoller(new StubChecksPendingIssueQueries([issue]));

        // Act
        await sut.RunChecksPassAsync(repository, provider, issueNumber: null, Now, CancellationToken.None);
        await _dbContext.SaveChangesAsync(CancellationToken.None);

        // Assert
        _dispatcher.DispatchedEvents.OfType<ChecksVerdictResolved>().ShouldHaveSingleItem()
            .Outcome.ShouldBe("still_failing");
    }

    [Fact]
    public async Task WhenInfrastructureRetriedChecksReadGreen_ResolvesPassed()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        ChecksPendingIssueInfo issue = BuildChecksPendingIssue() with { InfrastructureChecksRetryHeadSha = RedHead };
        StubIssueProvider provider = RetryProvider(issue, new Checks.Green());
        RepositoryPoller sut = BuildPoller(new StubChecksPendingIssueQueries([issue]));

        // Act
        await sut.RunChecksPassAsync(repository, provider, issueNumber: null, Now, CancellationToken.None);
        await _dbContext.SaveChangesAsync(CancellationToken.None);

        // Assert
        _dispatcher.DispatchedEvents.OfType<ChecksVerdictResolved>().ShouldHaveSingleItem()
            .Outcome.ShouldBe("passed");
    }

    // --- Checks retry before fix: a red verdict within the fix budget reruns its failing CI jobs once per head ---

    public static TheoryData<string, string> FixableFailures => new()
    {
        { "build", "FAILURE" },
        { "build", "TIMED_OUT" },
        { "test", "script_failure" },
        { "test", "job_execution_timeout" },
    };

    [Theory]
    [MemberData(nameof(FixableFailures))]
    public async Task WhenRedWithinTheFixBudget_RerunsTheFailingJobInsteadOfAVerdict(string checkName, string conclusion)
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        ChecksPendingIssueInfo issue = BuildChecksPendingIssue();
        FailingCheck failing = new(checkName, conclusion, null);
        StubIssueProvider provider = RetryProvider(issue, new Checks.Red([failing]));
        RepositoryPoller sut = BuildPoller(new StubChecksPendingIssueQueries([issue]));

        // Act
        bool changed = await sut.RunChecksPassAsync(repository, provider, issueNumber: null, Now, CancellationToken.None);
        await _dbContext.SaveChangesAsync(CancellationToken.None);

        // Assert
        ChecksRetriedBeforeFix retried = _dispatcher.DispatchedEvents.OfType<ChecksRetriedBeforeFix>().ShouldHaveSingleItem();
        retried.ShouldSatisfyAllConditions(
            () => changed.ShouldBeTrue(),
            () => provider.RetriedJobIds.ShouldBe([checkName == "build" ? 11L : 12L]),
            () => retried.RepositoryId.ShouldBe(repository.Id),
            () => retried.IssueNumber.ShouldBe(42),
            () => retried.HeadSha.ShouldBe(RedHead),
            () => retried.RetriedAt.ShouldBe(Now),
            () => _dispatcher.DispatchedEvents.OfType<ChecksVerdictResolved>().ShouldBeEmpty(),
            () => _dispatcher.DispatchedEvents.OfType<ChecksRetried>().ShouldBeEmpty(),
            () => _dispatcher.DispatchedEvents.OfType<ChecksInfrastructureRetried>().ShouldBeEmpty());
    }

    [Fact]
    public async Task WhenRedWithinTheFixBudget_RerunsEveryFailingJob()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        ChecksPendingIssueInfo issue = BuildChecksPendingIssue();
        StubIssueProvider provider = RetryProvider(issue, new Checks.Red([BuildCheck, TestCheck]));
        RepositoryPoller sut = BuildPoller(new StubChecksPendingIssueQueries([issue]));

        // Act
        await sut.RunChecksPassAsync(repository, provider, issueNumber: null, Now, CancellationToken.None);

        // Assert
        provider.RetriedJobIds.ShouldBe([11L, 12L]);
    }

    [Fact]
    public async Task WhenTheRerunBeforeFixIsSpentOnTheHead_ResolvesStillFailingWithoutRerunning()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        ChecksPendingIssueInfo issue = BuildChecksPendingIssue() with { FixChecksRetryHeadSha = RedHead };
        StubIssueProvider provider = RetryProvider(issue, new Checks.Red([BuildCheck]));
        RepositoryPoller sut = BuildPoller(new StubChecksPendingIssueQueries([issue]));

        // Act
        await sut.RunChecksPassAsync(repository, provider, issueNumber: null, Now, CancellationToken.None);
        await _dbContext.SaveChangesAsync(CancellationToken.None);

        // Assert
        provider.ShouldSatisfyAllConditions(
            () => provider.RetriedJobIds.ShouldBeEmpty(),
            () => _dispatcher.DispatchedEvents.OfType<ChecksRetriedBeforeFix>().ShouldBeEmpty(),
            () => _dispatcher.DispatchedEvents.OfType<ChecksVerdictResolved>().ShouldHaveSingleItem()
                .Outcome.ShouldBe("still_failing"));
    }

    [Fact]
    public async Task WhenTheRerunBeforeFixWasSpentOnAnEarlierHead_RerunsTheNewHeadOnce()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        ChecksPendingIssueInfo issue = BuildChecksPendingIssue() with { FixChecksRetryHeadSha = RedHead };
        StubIssueProvider provider = RetryProvider(issue, new Checks.Red([BuildCheck]), headSha: MovedHead);
        RepositoryPoller sut = BuildPoller(new StubChecksPendingIssueQueries([issue]));

        // Act
        await sut.RunChecksPassAsync(repository, provider, issueNumber: null, Now, CancellationToken.None);
        await _dbContext.SaveChangesAsync(CancellationToken.None);

        // Assert
        _dispatcher.DispatchedEvents.OfType<ChecksRetriedBeforeFix>().ShouldHaveSingleItem()
            .HeadSha.ShouldBe(MovedHead);
    }

    [Fact]
    public async Task WhenTheFixBudgetIsSpent_ResolvesStillFailingWithoutRerunning()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        ChecksPendingIssueInfo issue = BuildChecksPendingIssue() with { ChecksFixBudgetSpent = true };
        StubIssueProvider provider = RetryProvider(issue, new Checks.Red([BuildCheck]));
        RepositoryPoller sut = BuildPoller(new StubChecksPendingIssueQueries([issue]));

        // Act
        await sut.RunChecksPassAsync(repository, provider, issueNumber: null, Now, CancellationToken.None);
        await _dbContext.SaveChangesAsync(CancellationToken.None);

        // Assert
        provider.ShouldSatisfyAllConditions(
            () => provider.RetriedJobIds.ShouldBeEmpty(),
            () => _dispatcher.DispatchedEvents.OfType<ChecksVerdictResolved>().ShouldHaveSingleItem()
                .Outcome.ShouldBe("still_failing"));
    }

    [Fact]
    public async Task WhenARetryIsOwedForTheHeadAndCannotBeIssued_DoesNotRerunBeforeAFix()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        ChecksPendingIssueInfo issue = BuildChecksPendingIssue() with { OwedChecksRetryHeadSha = RedHead };
        StubIssueProvider provider = RetryProvider(
            issue,
            new Checks.Red([BuildCheck, TestCheck]),
            jobIds: new Dictionary<string, long> { ["build"] = 11 });
        RepositoryPoller sut = BuildPoller(new StubChecksPendingIssueQueries([issue]));

        // Act
        await sut.RunChecksPassAsync(repository, provider, issueNumber: null, Now, CancellationToken.None);
        await _dbContext.SaveChangesAsync(CancellationToken.None);

        // Assert
        provider.ShouldSatisfyAllConditions(
            () => provider.RetriedJobIds.ShouldBeEmpty(),
            () => _dispatcher.DispatchedEvents.OfType<ChecksRetriedBeforeFix>().ShouldBeEmpty(),
            () => _dispatcher.DispatchedEvents.OfType<ChecksVerdictResolved>().ShouldHaveSingleItem()
                .Outcome.ShouldBe("still_failing"));
    }

    [Fact]
    public async Task WhenAFailingCheckIsNotACiJob_RerunsNothingBeforeAFixAndResolvesStillFailing()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        ChecksPendingIssueInfo issue = BuildChecksPendingIssue();
        StubIssueProvider provider = RetryProvider(
            issue,
            new Checks.Red([BuildCheck, TestCheck]),
            jobIds: new Dictionary<string, long> { ["build"] = 11 });
        RepositoryPoller sut = BuildPoller(new StubChecksPendingIssueQueries([issue]));

        // Act
        await sut.RunChecksPassAsync(repository, provider, issueNumber: null, Now, CancellationToken.None);
        await _dbContext.SaveChangesAsync(CancellationToken.None);

        // Assert
        provider.ShouldSatisfyAllConditions(
            () => provider.RetriedJobIds.ShouldBeEmpty(),
            () => _dispatcher.DispatchedEvents.OfType<ChecksRetriedBeforeFix>().ShouldBeEmpty(),
            () => _dispatcher.DispatchedEvents.OfType<ChecksVerdictResolved>().ShouldHaveSingleItem()
                .Outcome.ShouldBe("still_failing"));
    }

    [Fact]
    public async Task WhenTheProviderRefusesEveryRerunBeforeAFix_ResolvesStillFailing()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        ChecksPendingIssueInfo issue = BuildChecksPendingIssue();
        StubIssueProvider provider = RetryProvider(
            issue,
            new Checks.Red([BuildCheck, TestCheck]),
            retryResults: new Dictionary<long, Result>
            {
                [11] = Result.Fail(CiJobRetryErrors.Refused(11, 403)),
                [12] = Result.Fail(CiJobRetryErrors.Refused(12, 429)),
            });
        RepositoryPoller sut = BuildPoller(new StubChecksPendingIssueQueries([issue]));

        // Act
        await sut.RunChecksPassAsync(repository, provider, issueNumber: null, Now, CancellationToken.None);
        await _dbContext.SaveChangesAsync(CancellationToken.None);

        // Assert
        provider.ShouldSatisfyAllConditions(
            () => provider.RetriedJobIds.ShouldBe([11L, 12L]),
            () => _dispatcher.DispatchedEvents.OfType<ChecksRetriedBeforeFix>().ShouldBeEmpty(),
            () => _dispatcher.DispatchedEvents.OfType<ChecksVerdictResolved>().ShouldHaveSingleItem()
                .Outcome.ShouldBe("still_failing"));
    }

    [Fact]
    public async Task WhenTheFirstRerunBeforeAFixSucceedsAndALaterOneIsRefused_CountsTheRerunAsIssued()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        ChecksPendingIssueInfo issue = BuildChecksPendingIssue();
        StubIssueProvider provider = RetryProvider(
            issue,
            new Checks.Red([BuildCheck, TestCheck]),
            retryResults: new Dictionary<long, Result> { [12] = Result.Fail(CiJobRetryErrors.Refused(12, 429)) });
        RepositoryPoller sut = BuildPoller(new StubChecksPendingIssueQueries([issue]));

        // Act
        await sut.RunChecksPassAsync(repository, provider, issueNumber: null, Now, CancellationToken.None);
        await _dbContext.SaveChangesAsync(CancellationToken.None);

        // Assert
        _dispatcher.DispatchedEvents.ShouldSatisfyAllConditions(
            () => _dispatcher.DispatchedEvents.OfType<ChecksRetriedBeforeFix>().ShouldHaveSingleItem(),
            () => _dispatcher.DispatchedEvents.OfType<ChecksVerdictResolved>().ShouldBeEmpty());
    }

    [Fact]
    public async Task WhenARedVerdictNamesNoFailingCheck_RerunsNothingAndResolvesStillFailing()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        ChecksPendingIssueInfo issue = BuildChecksPendingIssue();
        StubIssueProvider provider = RetryProvider(issue, new Checks.Red([]));
        RepositoryPoller sut = BuildPoller(new StubChecksPendingIssueQueries([issue]));

        // Act
        await sut.RunChecksPassAsync(repository, provider, issueNumber: null, Now, CancellationToken.None);
        await _dbContext.SaveChangesAsync(CancellationToken.None);

        // Assert
        _dispatcher.DispatchedEvents.ShouldSatisfyAllConditions(
            () => _dispatcher.DispatchedEvents.OfType<ChecksRetriedBeforeFix>().ShouldBeEmpty(),
            () => _dispatcher.DispatchedEvents.OfType<ChecksVerdictResolved>().ShouldHaveSingleItem()
                .Outcome.ShouldBe("still_failing"));
    }

    [Fact]
    public async Task WhenRerunChecksReadRedAfterTheGraceWindowWithoutReadingPending_ResolvesStillFailing()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        DateTimeOffset retriedAt = Now - RepositoryPoller.ChecksNoneGraceWindow;
        ChecksPendingIssueInfo issue = BuildChecksPendingIssue() with
        {
            EnteredChecksPendingAt = retriedAt,
            ChecksRetriedAt = retriedAt,
            FixChecksRetryHeadSha = RedHead,
        };
        StubIssueProvider provider = RetryProvider(issue, new Checks.Red([BuildCheck]));
        RepositoryPoller sut = BuildPoller(new StubChecksPendingIssueQueries([issue]));

        // Act
        await sut.RunChecksPassAsync(repository, provider, issueNumber: null, Now, CancellationToken.None);
        await _dbContext.SaveChangesAsync(CancellationToken.None);

        // Assert
        provider.ShouldSatisfyAllConditions(
            () => provider.RetriedJobIds.ShouldBeEmpty(),
            () => _dispatcher.DispatchedEvents.OfType<ChecksVerdictResolved>().ShouldHaveSingleItem()
                .Outcome.ShouldBe("still_failing"));
    }

    [Fact]
    public async Task WhenRerunChecksReadRedWithinTheGraceWindow_StaysInTheGate()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        DateTimeOffset retriedAt = Now - RepositoryPoller.ChecksNoneGraceWindow + TimeSpan.FromSeconds(1);
        ChecksPendingIssueInfo issue = BuildChecksPendingIssue() with
        {
            EnteredChecksPendingAt = retriedAt,
            ChecksRetriedAt = retriedAt,
            FixChecksRetryHeadSha = RedHead,
        };
        StubIssueProvider provider = RetryProvider(issue, new Checks.Red([BuildCheck]));
        RepositoryPoller sut = BuildPoller(new StubChecksPendingIssueQueries([issue]));

        // Act
        await sut.RunChecksPassAsync(repository, provider, issueNumber: null, Now, CancellationToken.None);
        await _dbContext.SaveChangesAsync(CancellationToken.None);

        // Assert
        _dispatcher.DispatchedEvents.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenRerunChecksReadGreen_ResolvesPassed()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        ChecksPendingIssueInfo issue = BuildChecksPendingIssue() with
        {
            ChecksRetriedAt = EnteredAt,
            FixChecksRetryHeadSha = RedHead,
        };
        StubIssueProvider provider = RetryProvider(issue, new Checks.Green());
        RepositoryPoller sut = BuildPoller(new StubChecksPendingIssueQueries([issue]));

        // Act
        await sut.RunChecksPassAsync(repository, provider, issueNumber: null, Now, CancellationToken.None);
        await _dbContext.SaveChangesAsync(CancellationToken.None);

        // Assert
        provider.ShouldSatisfyAllConditions(
            () => provider.RetriedJobIds.ShouldBeEmpty(),
            () => _dispatcher.DispatchedEvents.OfType<ChecksVerdictResolved>().ShouldHaveSingleItem()
                .Outcome.ShouldBe("passed"));
    }

    // --- Rebase-pending guard (ADR 0087) ---

    [Fact]
    public async Task WhenChecksNudgeArrivesWhileIssueIsRebasePending_AppliesNoVerdict()
    {
        // Arrange — the issue is rebase-pending, so it is not among the checks-pending issues the pass reads.
        MonitoredRepository repository = SeedRepository();
        StubChecksPendingIssueQueries issueQueries = new([]);
        StubIssueProvider provider = new(
            checksResults: new Dictionary<string, Result<Checks>>
            {
                ["https://github.com/owner/repo/pull/99"] = Result<Checks>.Ok(new Checks.Green()),
            });
        RepositoryPoller sut = BuildPoller(issueQueries);

        // Act
        bool changed = await sut.RunChecksPassAsync(repository, provider, issueNumber: 42, Now, CancellationToken.None);

        // Assert
        changed.ShouldBeFalse();
        _dispatcher.DispatchedEvents.OfType<ChecksVerdictResolved>().ShouldBeEmpty();
    }

    // --- Draft pull requests stay drafts while the checks gate runs ---

    [Fact]
    public async Task WhenChecksPendingPullRequestIsADraft_LeavesItADraft()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        ChecksPendingIssueInfo issue = BuildChecksPendingIssue();
        StubChecksPendingIssueQueries issueQueries = new([issue]);
        StubIssueProvider provider = new(
            checksResults: new Dictionary<string, Result<Checks>>
            {
                [issue.PullRequestUrl] = Result<Checks>.Ok(new Checks.Green()),
            },
            pullRequestStateResults: new Dictionary<string, Result<PullRequestState>>
            {
                [issue.PullRequestUrl] = Result<PullRequestState>.Ok(
                    new PullRequestState.Open(CommitSha.From(RedHead), IsDraft: true)),
            });
        RepositoryPoller sut = BuildPoller(issueQueries);

        // Act
        await sut.RunChecksPassAsync(repository, provider, issueNumber: null, Now, CancellationToken.None);

        // Assert
        provider.MarkReadyCalls.ShouldBeEmpty();
        _dispatcher.DispatchedEvents.OfType<PullRequestMarkedReady>().ShouldBeEmpty();
    }

    // --- Green verdict → "passed" ---

    [Fact]
    public async Task WhenChecksGreen_RecordsChecksVerdictResolvedWithOutcomePassed()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        ChecksPendingIssueInfo issue = BuildChecksPendingIssue();
        StubChecksPendingIssueQueries issueQueries = new([issue]);
        StubIssueProvider provider = new(
            checksResults: new Dictionary<string, Result<Checks>>
            {
                [issue.PullRequestUrl] = Result<Checks>.Ok(new Checks.Green()),
            });
        RepositoryPoller sut = BuildPoller(issueQueries);

        // Act
        Result result = await sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        ChecksVerdictResolved resolved = _dispatcher.DispatchedEvents
            .OfType<ChecksVerdictResolved>()
            .ShouldHaveSingleItem();
        resolved.ShouldSatisfyAllConditions(
            () => resolved.RepositoryId.ShouldBe(repository.Id),
            () => resolved.IssueNumber.ShouldBe(42),
            () => resolved.Outcome.ShouldBe("passed"),
            () => resolved.FailingChecks.ShouldBeEmpty());
    }

    // --- Red verdict → "still_failing" with failing checks list ---

    [Fact]
    public async Task WhenChecksRed_RecordsChecksVerdictResolvedWithOutcomeStillFailing()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        ChecksPendingIssueInfo issue = BuildChecksPendingIssue();
        FailingCheck failingCheck = new("CI / build", "failure", "https://github.com/owner/repo/actions/runs/1");
        StubChecksPendingIssueQueries issueQueries = new([issue]);
        StubIssueProvider provider = new(
            checksResults: new Dictionary<string, Result<Checks>>
            {
                [issue.PullRequestUrl] = Result<Checks>.Ok(new Checks.Red([failingCheck])),
            });
        RepositoryPoller sut = BuildPoller(issueQueries);

        // Act
        Result result = await sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        ChecksVerdictResolved resolved = _dispatcher.DispatchedEvents
            .OfType<ChecksVerdictResolved>()
            .ShouldHaveSingleItem();
        resolved.ShouldSatisfyAllConditions(
            () => resolved.Outcome.ShouldBe("still_failing"),
            () => resolved.FailingChecks.ShouldHaveSingleItem(),
            () => resolved.FailingChecks[0].ShouldBe(failingCheck));
    }

    // --- Red verdict whose failing checks never ran their script → "infrastructure_failed" (issue #969) ---

    [Fact]
    public async Task WhenEveryRedCheckIsAnInfrastructureFailure_RecordsChecksVerdictResolvedWithOutcomeInfrastructureFailed()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        ChecksPendingIssueInfo issue = BuildChecksPendingIssue();
        FailingCheck failingCheck = new(
            "build", "ci_quota_exceeded", "https://gitlab.com/group/project/-/jobs/1", IsInfrastructureFailure: true);
        StubChecksPendingIssueQueries issueQueries = new([issue]);
        StubIssueProvider provider = new(
            checksResults: new Dictionary<string, Result<Checks>>
            {
                [issue.PullRequestUrl] = Result<Checks>.Ok(new Checks.Red([failingCheck])),
            });
        RepositoryPoller sut = BuildPoller(issueQueries);

        // Act
        Result result = await sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        ChecksVerdictResolved resolved = _dispatcher.DispatchedEvents
            .OfType<ChecksVerdictResolved>()
            .ShouldHaveSingleItem();
        resolved.ShouldSatisfyAllConditions(
            () => resolved.Outcome.ShouldBe("infrastructure_failed"),
            () => resolved.FailingChecks.ShouldHaveSingleItem().ShouldBe(failingCheck));
    }

    [Fact]
    public async Task WhenARedVerdictMixesInfrastructureAndScriptFailures_RecordsOutcomeStillFailing()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        ChecksPendingIssueInfo issue = BuildChecksPendingIssue();
        StubChecksPendingIssueQueries issueQueries = new([issue]);
        StubIssueProvider provider = new(
            checksResults: new Dictionary<string, Result<Checks>>
            {
                [issue.PullRequestUrl] = Result<Checks>.Ok(new Checks.Red(
                [
                    new FailingCheck("build", "ci_quota_exceeded", null, IsInfrastructureFailure: true),
                    new FailingCheck("test", "script_failure", null),
                ])),
            });
        RepositoryPoller sut = BuildPoller(issueQueries);

        // Act
        await sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        _dispatcher.DispatchedEvents
            .OfType<ChecksVerdictResolved>()
            .ShouldHaveSingleItem()
            .Outcome.ShouldBe("still_failing");
    }

    // --- Unfinished verdict → "unfinished" ---

    [Fact]
    public async Task WhenChecksUnfinished_RecordsChecksVerdictResolvedWithOutcomeUnfinished()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        ChecksPendingIssueInfo issue = BuildChecksPendingIssue();
        StubChecksPendingIssueQueries issueQueries = new([issue]);
        StubIssueProvider provider = new(
            checksResults: new Dictionary<string, Result<Checks>>
            {
                [issue.PullRequestUrl] = Result<Checks>.Ok(new Checks.Unfinished()),
            });
        RepositoryPoller sut = BuildPoller(issueQueries);

        // Act
        Result result = await sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        ChecksVerdictResolved resolved = _dispatcher.DispatchedEvents
            .OfType<ChecksVerdictResolved>()
            .ShouldHaveSingleItem();
        resolved.ShouldSatisfyAllConditions(
            () => resolved.Outcome.ShouldBe("unfinished"),
            () => resolved.FailingChecks.ShouldBeEmpty());
    }

    // --- Unreadable verdict → "unreadable" ---

    [Fact]
    public async Task WhenChecksUnreadable_RecordsChecksVerdictResolvedWithOutcomeUnreadable()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        ChecksPendingIssueInfo issue = BuildChecksPendingIssue();
        StubChecksPendingIssueQueries issueQueries = new([issue]);
        StubIssueProvider provider = new(
            checksResults: new Dictionary<string, Result<Checks>>
            {
                [issue.PullRequestUrl] = Result<Checks>.Ok(new Checks.Unreadable()),
            });
        RepositoryPoller sut = BuildPoller(issueQueries);

        // Act
        Result result = await sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        ChecksVerdictResolved resolved = _dispatcher.DispatchedEvents
            .OfType<ChecksVerdictResolved>()
            .ShouldHaveSingleItem();
        resolved.ShouldSatisfyAllConditions(
            () => resolved.Outcome.ShouldBe("unreadable"),
            () => resolved.FailingChecks.ShouldBeEmpty());
    }

    // --- Every verdict carries the head commit from the same poll's status read ---

    public static TheoryData<string, string> VerdictOutcomes => new()
    {
        { "green", "passed" },
        { "red", "still_failing" },
        { "infrastructure_red", "infrastructure_failed" },
        { "none_detected", "none_detected" },
        { "unfinished", "unfinished" },
        { "unreadable", "unreadable" },
    };

    [Theory]
    [MemberData(nameof(VerdictOutcomes))]
    public async Task WhenVerdictResolves_CarriesHeadShaFromStatusRead(string verdict, string expectedOutcome)
    {
        // Arrange — elapsed 10 min, past the none-detected grace window
        const string headSha = "3d5f7b9e1a2c4e6a8c0e2b4d6f8a0c1e3a5c7e9b";
        MonitoredRepository repository = SeedRepository();
        ChecksPendingIssueInfo issue = BuildChecksPendingIssue();
        StubChecksPendingIssueQueries issueQueries = new([issue]);
        Checks checks = verdict switch
        {
            "green" => new Checks.Green(),
            "red" => new Checks.Red([new FailingCheck("CI / build", "failure", "https://github.com/owner/repo/actions/runs/1")]),
            "infrastructure_red" => new Checks.Red(
                [new FailingCheck("build", "ci_quota_exceeded", "https://gitlab.com/group/project/-/jobs/1", IsInfrastructureFailure: true)]),
            "none_detected" => new Checks.NoneDetected(),
            "unfinished" => new Checks.Unfinished(),
            _ => new Checks.Unreadable(),
        };
        StubIssueProvider provider = new(
            checksResults: new Dictionary<string, Result<Checks>>
            {
                [issue.PullRequestUrl] = Result<Checks>.Ok(checks),
            },
            pullRequestStateResults: new Dictionary<string, Result<PullRequestState>>
            {
                [issue.PullRequestUrl] = Result<PullRequestState>.Ok(
                    new PullRequestState.Open(CommitSha.From(headSha), IsDraft: false)),
            });
        RepositoryPoller sut = BuildPoller(issueQueries);

        // Act
        await sut.RunChecksPassAsync(repository, provider, issueNumber: 42, Now, CancellationToken.None);

        // Assert
        ChecksVerdictResolved resolved = _dispatcher.DispatchedEvents
            .OfType<ChecksVerdictResolved>()
            .ShouldHaveSingleItem();
        resolved.ShouldSatisfyAllConditions(
            () => resolved.Outcome.ShouldBe(expectedOutcome),
            () => resolved.HeadSha.ShouldBe(headSha));
    }

    // --- Every verdict carries the live Merge When Checks Pass setting (ADR 0105) ---

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WhenVerdictResolves_CarriesTheRepositoryMergeSettingAsAutoMerge(bool mergeWhenChecksPass)
    {
        // Arrange
        MonitoredRepository repository = SeedRepository(mergeWhenChecksPass);
        ChecksPendingIssueInfo issue = BuildChecksPendingIssue();
        StubChecksPendingIssueQueries issueQueries = new([issue]);
        StubIssueProvider provider = new(
            checksResults: new Dictionary<string, Result<Checks>>
            {
                [issue.PullRequestUrl] = Result<Checks>.Ok(new Checks.Green()),
            });
        RepositoryPoller sut = BuildPoller(issueQueries);

        // Act
        await sut.RunChecksPassAsync(repository, provider, issueNumber: 42, Now, CancellationToken.None);

        // Assert
        _dispatcher.DispatchedEvents
            .OfType<ChecksVerdictResolved>()
            .ShouldHaveSingleItem()
            .AutoMerge.ShouldBe(mergeWhenChecksPass);
    }

    [Fact]
    public async Task WhenSettingTurnedOnAfterEnteringChecksPending_VerdictReadsTheLiveSetting()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository(mergeWhenChecksPass: false);
        repository.SetMergeWhenChecksPass(true);
        ChecksPendingIssueInfo issue = BuildChecksPendingIssue();
        StubIssueProvider provider = new(
            checksResults: new Dictionary<string, Result<Checks>>
            {
                [issue.PullRequestUrl] = Result<Checks>.Ok(new Checks.Green()),
            });
        RepositoryPoller sut = BuildPoller(new StubChecksPendingIssueQueries([issue]));

        // Act
        await sut.RunChecksPassAsync(repository, provider, issueNumber: 42, Now, CancellationToken.None);

        // Assert
        _dispatcher.DispatchedEvents.OfType<ChecksVerdictResolved>().ShouldHaveSingleItem().AutoMerge.ShouldBeTrue();
    }

    [Fact]
    public async Task WhenVerdictResolves_ReviewPullRequestsIsOnByDefault()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        ChecksPendingIssueInfo issue = BuildChecksPendingIssue();
        StubIssueProvider provider = new(
            checksResults: new Dictionary<string, Result<Checks>>
            {
                [issue.PullRequestUrl] = Result<Checks>.Ok(new Checks.Green()),
            });
        RepositoryPoller sut = BuildPoller(new StubChecksPendingIssueQueries([issue]));

        // Act
        await sut.RunChecksPassAsync(repository, provider, issueNumber: 42, Now, CancellationToken.None);

        // Assert
        _dispatcher.DispatchedEvents.OfType<ChecksVerdictResolved>().ShouldHaveSingleItem()
            .ReviewPullRequests.ShouldBeTrue();
    }

    [Fact]
    public async Task WhenReviewPullRequestsIsTurnedOff_VerdictCarriesIt()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        repository.SetReviewPullRequests(false);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        ChecksPendingIssueInfo issue = BuildChecksPendingIssue();
        StubIssueProvider provider = new(
            checksResults: new Dictionary<string, Result<Checks>>
            {
                [issue.PullRequestUrl] = Result<Checks>.Ok(new Checks.Green()),
            });
        RepositoryPoller sut = BuildPoller(new StubChecksPendingIssueQueries([issue]));

        // Act
        await sut.RunChecksPassAsync(repository, provider, issueNumber: 42, Now, CancellationToken.None);

        // Assert
        _dispatcher.DispatchedEvents.OfType<ChecksVerdictResolved>().ShouldHaveSingleItem()
            .ReviewPullRequests.ShouldBeFalse();
    }

    // --- NoneDetected within grace window → no event ---

    [Fact]
    public async Task WhenChecksNoneDetectedAndElapsedLessThanGraceWindow_RecordsNoEvent()
    {
        // Arrange — elapsed = 4 min 59 sec, grace = 5 min
        MonitoredRepository repository = SeedRepository();
        DateTimeOffset enteredAt = Now.AddMinutes(-4).AddSeconds(-59);
        ChecksPendingIssueInfo issue = BuildChecksPendingIssue(enteredChecksPendingAt: enteredAt);
        StubChecksPendingIssueQueries issueQueries = new([issue]);
        StubIssueProvider provider = new(
            checksResults: new Dictionary<string, Result<Checks>>
            {
                [issue.PullRequestUrl] = Result<Checks>.Ok(new Checks.NoneDetected()),
            });
        RepositoryPoller sut = BuildPoller(issueQueries);

        // Act
        Result result = await sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        _dispatcher.DispatchedEvents.OfType<ChecksVerdictResolved>().ShouldBeEmpty();
    }

    // --- NoneDetected at or after grace window → "none_detected" ---

    [Fact]
    public async Task WhenChecksNoneDetectedAndElapsedEqualToGraceWindow_RecordsChecksVerdictResolvedWithOutcomeNoneDetected()
    {
        // Arrange — elapsed exactly = 5 min (grace boundary)
        MonitoredRepository repository = SeedRepository();
        DateTimeOffset enteredAt = Now.AddMinutes(-5);
        ChecksPendingIssueInfo issue = BuildChecksPendingIssue(enteredChecksPendingAt: enteredAt);
        StubChecksPendingIssueQueries issueQueries = new([issue]);
        StubIssueProvider provider = new(
            checksResults: new Dictionary<string, Result<Checks>>
            {
                [issue.PullRequestUrl] = Result<Checks>.Ok(new Checks.NoneDetected()),
            });
        RepositoryPoller sut = BuildPoller(issueQueries);

        // Act
        Result result = await sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        ChecksVerdictResolved resolved = _dispatcher.DispatchedEvents
            .OfType<ChecksVerdictResolved>()
            .ShouldHaveSingleItem();
        resolved.ShouldSatisfyAllConditions(
            () => resolved.Outcome.ShouldBe("none_detected"),
            () => resolved.FailingChecks.ShouldBeEmpty());
    }

    [Fact]
    public async Task WhenChecksNoneDetectedAndElapsedGreaterThanGraceWindow_RecordsChecksVerdictResolvedWithOutcomeNoneDetected()
    {
        // Arrange — elapsed = 10 min, grace = 5 min
        MonitoredRepository repository = SeedRepository();
        DateTimeOffset enteredAt = Now.AddMinutes(-10);
        ChecksPendingIssueInfo issue = BuildChecksPendingIssue(enteredChecksPendingAt: enteredAt);
        StubChecksPendingIssueQueries issueQueries = new([issue]);
        StubIssueProvider provider = new(
            checksResults: new Dictionary<string, Result<Checks>>
            {
                [issue.PullRequestUrl] = Result<Checks>.Ok(new Checks.NoneDetected()),
            });
        RepositoryPoller sut = BuildPoller(issueQueries);

        // Act
        Result result = await sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        ChecksVerdictResolved resolved = _dispatcher.DispatchedEvents
            .OfType<ChecksVerdictResolved>()
            .ShouldHaveSingleItem();
        resolved.Outcome.ShouldBe("none_detected");
    }

    // --- Pending within upper bound → no event ---

    [Fact]
    public async Task WhenChecksPendingAndElapsedLessThanUpperBound_RecordsNoEvent()
    {
        // Arrange — elapsed = 59 min, upper bound = 60 min
        MonitoredRepository repository = SeedRepository();
        DateTimeOffset enteredAt = Now.AddMinutes(-59);
        ChecksPendingIssueInfo issue = BuildChecksPendingIssue(enteredChecksPendingAt: enteredAt);
        StubChecksPendingIssueQueries issueQueries = new([issue]);
        StubIssueProvider provider = new(
            checksResults: new Dictionary<string, Result<Checks>>
            {
                [issue.PullRequestUrl] = Result<Checks>.Ok(new Checks.Pending()),
            });
        RepositoryPoller sut = BuildPoller(issueQueries);

        // Act
        Result result = await sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        _dispatcher.DispatchedEvents.OfType<ChecksVerdictResolved>().ShouldBeEmpty();
    }

    // --- Pending at or after upper bound → "unfinished" ---

    [Fact]
    public async Task WhenChecksPendingAndElapsedEqualToUpperBound_RecordsChecksVerdictResolvedWithOutcomeUnfinished()
    {
        // Arrange — elapsed exactly = 60 min (upper bound boundary)
        MonitoredRepository repository = SeedRepository();
        DateTimeOffset enteredAt = Now.AddMinutes(-60);
        ChecksPendingIssueInfo issue = BuildChecksPendingIssue(enteredChecksPendingAt: enteredAt);
        StubChecksPendingIssueQueries issueQueries = new([issue]);
        StubIssueProvider provider = new(
            checksResults: new Dictionary<string, Result<Checks>>
            {
                [issue.PullRequestUrl] = Result<Checks>.Ok(new Checks.Pending()),
            });
        RepositoryPoller sut = BuildPoller(issueQueries);

        // Act
        Result result = await sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        ChecksVerdictResolved resolved = _dispatcher.DispatchedEvents
            .OfType<ChecksVerdictResolved>()
            .ShouldHaveSingleItem();
        resolved.ShouldSatisfyAllConditions(
            () => resolved.Outcome.ShouldBe("unfinished"),
            () => resolved.FailingChecks.ShouldBeEmpty());
    }

    [Fact]
    public async Task WhenChecksPendingAndElapsedGreaterThanUpperBound_RecordsChecksVerdictResolvedWithOutcomeUnfinished()
    {
        // Arrange — elapsed = 90 min, upper bound = 60 min
        MonitoredRepository repository = SeedRepository();
        DateTimeOffset enteredAt = Now.AddMinutes(-90);
        ChecksPendingIssueInfo issue = BuildChecksPendingIssue(enteredChecksPendingAt: enteredAt);
        StubChecksPendingIssueQueries issueQueries = new([issue]);
        StubIssueProvider provider = new(
            checksResults: new Dictionary<string, Result<Checks>>
            {
                [issue.PullRequestUrl] = Result<Checks>.Ok(new Checks.Pending()),
            });
        RepositoryPoller sut = BuildPoller(issueQueries);

        // Act
        Result result = await sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        ChecksVerdictResolved resolved = _dispatcher.DispatchedEvents
            .OfType<ChecksVerdictResolved>()
            .ShouldHaveSingleItem();
        resolved.Outcome.ShouldBe("unfinished");
    }

    // --- No checks-pending issues → no event ---

    [Fact]
    public async Task WhenNoChecksPendingIssues_RecordsNoChecksVerdictResolvedEvents()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        StubChecksPendingIssueQueries issueQueries = new([]);
        StubIssueProvider provider = new();
        RepositoryPoller sut = BuildPoller(issueQueries);

        // Act
        Result result = await sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        _dispatcher.DispatchedEvents.OfType<ChecksVerdictResolved>().ShouldBeEmpty();
    }

    // --- Closed/merged handling mirrors the review pass ---

    [Fact]
    public async Task WhenChecksPendingIssueIsClosedOnProvider_RaisesProviderIssueClosed()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        ChecksPendingIssueInfo issue = BuildChecksPendingIssue(issueNumber: 55);
        StubChecksPendingIssueQueries issueQueries = new([issue]);
        StubIssueProvider provider = new(
            isClosedResults: new Dictionary<int, Result<bool>>
            {
                [55] = Result<bool>.Ok(true),
            });
        RepositoryPoller sut = BuildPoller(issueQueries);

        // Act
        Result result = await sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        ProviderIssueClosed closed = _dispatcher.DispatchedEvents
            .OfType<ProviderIssueClosed>()
            .ShouldHaveSingleItem();
        closed.ShouldSatisfyAllConditions(
            () => closed.RepositoryId.ShouldBe(repository.Id),
            () => closed.IssueNumber.ShouldBe(55));
        _dispatcher.DispatchedEvents.OfType<ChecksVerdictResolved>().ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenChecksPendingIssuePullRequestIsClosedWithoutMerge_RaisesProviderPullRequestClosed()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        string prUrl = "https://github.com/owner/repo/pull/99";
        ChecksPendingIssueInfo issue = BuildChecksPendingIssue(issueNumber: 55, pullRequestUrl: prUrl);
        StubChecksPendingIssueQueries issueQueries = new([issue]);
        StubIssueProvider provider = new(
            isClosedResults: new Dictionary<int, Result<bool>>
            {
                [55] = Result<bool>.Ok(false),
            },
            pullRequestStateResults: new Dictionary<string, Result<PullRequestState>>
            {
                [prUrl] = Result<PullRequestState>.Ok(new PullRequestState.Closed()),
            });
        RepositoryPoller sut = BuildPoller(issueQueries);

        // Act
        Result result = await sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        ProviderPullRequestClosed closed = _dispatcher.DispatchedEvents
            .OfType<ProviderPullRequestClosed>()
            .ShouldHaveSingleItem();
        closed.ShouldSatisfyAllConditions(
            () => closed.RepositoryId.ShouldBe(repository.Id),
            () => closed.IssueNumber.ShouldBe(55));
        _dispatcher.DispatchedEvents.OfType<ChecksVerdictResolved>().ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenChecksPendingIssuePullRequestIsMerged_RaisesNoChecksVerdictResolved()
    {
        // Arrange — merged PR: same as review pass, records nothing for the merged case itself
        MonitoredRepository repository = SeedRepository();
        string prUrl = "https://github.com/owner/repo/pull/99";
        ChecksPendingIssueInfo issue = BuildChecksPendingIssue(issueNumber: 55, pullRequestUrl: prUrl);
        StubChecksPendingIssueQueries issueQueries = new([issue]);
        StubIssueProvider provider = new(
            isClosedResults: new Dictionary<int, Result<bool>>
            {
                [55] = Result<bool>.Ok(false),
            },
            pullRequestStateResults: new Dictionary<string, Result<PullRequestState>>
            {
                [prUrl] = Result<PullRequestState>.Ok(new PullRequestState.Merged()),
            });
        RepositoryPoller sut = BuildPoller(issueQueries);

        // Act
        Result result = await sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        _dispatcher.DispatchedEvents.OfType<ChecksVerdictResolved>().ShouldBeEmpty();
        _dispatcher.DispatchedEvents.OfType<ProviderIssueClosed>().ShouldBeEmpty();
        _dispatcher.DispatchedEvents.OfType<ProviderPullRequestClosed>().ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenChecksPendingIssuePullRequestIsMergedAndIssueIsOpen_ReadsNoChecks()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        string prUrl = "https://github.com/owner/repo/pull/99";
        ChecksPendingIssueInfo issue = BuildChecksPendingIssue(issueNumber: 55, pullRequestUrl: prUrl);
        StubChecksPendingIssueQueries issueQueries = new([issue]);
        StubIssueProvider provider = new(
            isClosedResults: new Dictionary<int, Result<bool>>
            {
                [55] = Result<bool>.Ok(false),
            },
            pullRequestStateResults: new Dictionary<string, Result<PullRequestState>>
            {
                [prUrl] = Result<PullRequestState>.Ok(new PullRequestState.Merged()),
            });
        RepositoryPoller sut = BuildPoller(issueQueries);

        // Act
        Result result = await sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        provider.GetChecksCalls.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenChecksPendingIssuePullRequestReadFails_ReadsNoChecksAndRecordsNoVerdict()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        string prUrl = "https://github.com/owner/repo/pull/99";
        ChecksPendingIssueInfo issue = BuildChecksPendingIssue(issueNumber: 55, pullRequestUrl: prUrl);
        StubChecksPendingIssueQueries issueQueries = new([issue]);
        StubIssueProvider provider = new(
            pullRequestStateResults: new Dictionary<string, Result<PullRequestState>>
            {
                [prUrl] = Result<PullRequestState>.Fail(PullRequestStateErrors.MissingHead()),
            });
        RepositoryPoller sut = BuildPoller(issueQueries);

        // Act
        await sut.RunChecksPassAsync(repository, provider, issueNumber: null, Now, CancellationToken.None);

        // Assert
        provider.GetChecksCalls.ShouldBeEmpty();
        _dispatcher.DispatchedEvents.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenGetChecksFailsForChecksPendingIssue_SkipsThatIssueAndContinues()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        string prUrl1 = "https://github.com/owner/repo/pull/10";
        string prUrl2 = "https://github.com/owner/repo/pull/20";
        ChecksPendingIssueInfo failingIssue = BuildChecksPendingIssue(issueNumber: 10, pullRequestUrl: prUrl1);
        ChecksPendingIssueInfo successIssue = BuildChecksPendingIssue(issueNumber: 20, pullRequestUrl: prUrl2);
        StubChecksPendingIssueQueries issueQueries = new([failingIssue, successIssue]);
        StubIssueProvider provider = new(
            checksResults: new Dictionary<string, Result<Checks>>
            {
                [prUrl1] = Result<Checks>.Fail(new Error("GitHub.Unavailable", "Provider error")),
                [prUrl2] = Result<Checks>.Ok(new Checks.Green()),
            });
        RepositoryPoller sut = BuildPoller(issueQueries);

        // Act
        Result result = await sut.PollAsync(repository, provider, Now, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        IReadOnlyList<ChecksVerdictResolved> events = _dispatcher.DispatchedEvents
            .OfType<ChecksVerdictResolved>()
            .ToList();
        events.Count.ShouldBe(1);
        events.ShouldContain(e => e.IssueNumber == 20);
        events.ShouldNotContain(e => e.IssueNumber == 10);
    }

    // --- Plan-limited repository: the gate reads Foundry's own Checks Run of the head (ADR 0146) ---

    private const string FoundryHead = "abcdefabcdefabcdefabcdefabcdefabcdefabcd";

    private MonitoredRepository SeedPlanLimitedRepository(bool mergeWhenChecksPass = false)
    {
        MonitoredRepository repository = SeedRepository(mergeWhenChecksPass);
        repository.RecordBranchRulesAvailability(unavailableOnPlan: true, rulesMissing: true);
        return repository;
    }

    private static StubIssueProvider FoundryProvider(ChecksPendingIssueInfo issue, Checks providerChecks) =>
        RetryProvider(issue, providerChecks, headSha: FoundryHead);

    private async Task<(bool Changed, StubIssueProvider Provider)> RunFoundryChecksPassAsync(
        MonitoredRepository repository,
        FakeChecksRuns checksRuns,
        ChecksPendingIssueInfo? issue = null,
        Checks? providerChecks = null,
        DateTimeOffset? now = null)
    {
        issue ??= BuildChecksPendingIssue();
        StubIssueProvider provider = FoundryProvider(issue, providerChecks ?? new Checks.Green());
        RepositoryPoller sut = BuildPoller(new StubChecksPendingIssueQueries([issue]), checksRuns);
        bool changed = await sut.RunChecksPassAsync(repository, provider, issueNumber: null, now ?? Now, CancellationToken.None);
        return (changed, provider);
    }

    [Theory]
    [InlineData("green")]
    [InlineData("red")]
    [InlineData("none")]
    public async Task WhenPlanLimitedAndTheHeadHasNoChecksRun_RequestsOneAndNeverReadsProviderChecks(string providerRead)
    {
        // Arrange
        MonitoredRepository repository = SeedPlanLimitedRepository();
        FakeChecksRuns checksRuns = new();
        Checks providerChecks = providerRead switch
        {
            "green" => new Checks.Green(),
            "red" => new Checks.Red([BuildCheck]),
            _ => new Checks.NoneDetected(),
        };

        // Act
        (bool changed, StubIssueProvider provider) = await RunFoundryChecksPassAsync(
            repository,
            checksRuns,
            providerChecks: providerChecks,
            now: EnteredAt + RepositoryPoller.ChecksPendingUpperBound);

        // Assert
        checksRuns.Requests.ShouldSatisfyAllConditions(
            () => checksRuns.Requests.ShouldBe([(repository.Id, 42, "feat/42-branch", FoundryHead)]),
            () => provider.GetChecksCalls.ShouldBeEmpty(),
            () => _dispatcher.DispatchedEvents.ShouldBeEmpty(),
            () => changed.ShouldBeFalse());
    }

    [Fact]
    public async Task WhenPlanLimitedAndTheRunnerRefusesTheRequestBeforeTheUpperBound_StaysInTheGate()
    {
        // Arrange
        MonitoredRepository repository = SeedPlanLimitedRepository();
        FakeChecksRuns checksRuns = new() { RefusesRequests = true };

        // Act
        await RunFoundryChecksPassAsync(repository, checksRuns);

        // Assert
        _dispatcher.DispatchedEvents.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenPlanLimitedAndTheRunnerRefusesTheRequestAtTheUpperBound_ResolvesUnfinished()
    {
        // Arrange
        MonitoredRepository repository = SeedPlanLimitedRepository();
        FakeChecksRuns checksRuns = new() { RefusesRequests = true };

        // Act
        await RunFoundryChecksPassAsync(repository, checksRuns, now: EnteredAt + RepositoryPoller.ChecksPendingUpperBound);

        // Assert
        _dispatcher.DispatchedEvents.OfType<ChecksVerdictResolved>().ShouldHaveSingleItem()
            .Outcome.ShouldBe("unfinished");
    }

    [Theory]
    [InlineData("queued")]
    [InlineData("running")]
    public async Task WhenPlanLimitedAndTheChecksRunIsUnfinishedPastTheUpperBound_StaysInTheGate(string state)
    {
        // Arrange
        MonitoredRepository repository = SeedPlanLimitedRepository();
        ChecksRunState runState = state == "queued"
            ? new ChecksRunState.Queued()
            : new ChecksRunState.Running(EnteredAt);
        FakeChecksRuns checksRuns = new FakeChecksRuns().With(repository.Id, FoundryHead, runState);

        // Act
        (_, StubIssueProvider provider) = await RunFoundryChecksPassAsync(
            repository,
            checksRuns,
            now: EnteredAt + RepositoryPoller.ChecksPendingUpperBound + TimeSpan.FromMinutes(1));

        // Assert
        checksRuns.ShouldSatisfyAllConditions(
            () => _dispatcher.DispatchedEvents.ShouldBeEmpty(),
            () => checksRuns.Requests.ShouldBeEmpty(),
            () => provider.GetChecksCalls.ShouldBeEmpty());
    }

    [Fact]
    public async Task WhenPlanLimitedAndTheChecksRunPassed_ResolvesPassedWithNoFailingChecks()
    {
        // Arrange
        MonitoredRepository repository = SeedPlanLimitedRepository(mergeWhenChecksPass: true);
        FakeChecksRuns checksRuns = new FakeChecksRuns().Finished(repository.Id, FoundryHead, new ChecksRunResult.Passed());

        // Act
        (bool changed, StubIssueProvider provider) = await RunFoundryChecksPassAsync(
            repository,
            checksRuns,
            providerChecks: new Checks.Red([BuildCheck]));

        // Assert
        ChecksVerdictResolved resolved = _dispatcher.DispatchedEvents.OfType<ChecksVerdictResolved>().ShouldHaveSingleItem();
        resolved.ShouldSatisfyAllConditions(
            () => resolved.Outcome.ShouldBe("passed"),
            () => resolved.FailingChecks.ShouldBeEmpty(),
            () => resolved.HeadSha.ShouldBe(FoundryHead),
            () => resolved.AutoMerge.ShouldBeTrue(),
            () => provider.GetChecksCalls.ShouldBeEmpty(),
            () => changed.ShouldBeFalse());
    }

    [Fact]
    public async Task WhenPlanLimitedAndTheChecksRunFailed_ResolvesStillFailingNamingTheChecksScript()
    {
        // Arrange
        MonitoredRepository repository = SeedPlanLimitedRepository();
        FakeChecksRuns checksRuns = new FakeChecksRuns().Finished(repository.Id, FoundryHead, new ChecksRunResult.Failed(1));

        // Act
        await RunFoundryChecksPassAsync(repository, checksRuns, providerChecks: new Checks.Green());

        // Assert
        ChecksVerdictResolved resolved = _dispatcher.DispatchedEvents.OfType<ChecksVerdictResolved>().ShouldHaveSingleItem();
        resolved.ShouldSatisfyAllConditions(
            () => resolved.Outcome.ShouldBe("still_failing"),
            () => resolved.FailingChecks.ShouldBe([new FailingCheck(".foundry/checks.sh", "failure", null)]));
    }

    [Fact]
    public async Task WhenPlanLimitedAndTheChecksRunFailed_RerunsNoCiJobBeforeAFix()
    {
        // Arrange
        MonitoredRepository repository = SeedPlanLimitedRepository();
        FakeChecksRuns checksRuns = new FakeChecksRuns().Finished(repository.Id, FoundryHead, new ChecksRunResult.Failed(1));

        // Act
        (_, StubIssueProvider provider) = await RunFoundryChecksPassAsync(
            repository,
            checksRuns,
            providerChecks: new Checks.Red([BuildCheck]));

        // Assert
        provider.ShouldSatisfyAllConditions(
            () => provider.RetriedJobIds.ShouldBeEmpty(),
            () => _dispatcher.DispatchedEvents.OfType<ChecksRetriedBeforeFix>().ShouldBeEmpty(),
            () => _dispatcher.DispatchedEvents.OfType<ChecksVerdictResolved>().ShouldHaveSingleItem()
                .Outcome.ShouldBe("still_failing"));
    }

    [Fact]
    public async Task WhenPlanLimitedAndTheChecksCouldNotRun_ResolvesInfrastructureFailedWithoutRetryingCiJobs()
    {
        // Arrange
        MonitoredRepository repository = SeedPlanLimitedRepository();
        FakeChecksRuns checksRuns = new FakeChecksRuns().Finished(
            repository.Id,
            FoundryHead,
            new ChecksRunResult.CouldNotRun(ChecksRunFault.CommandNotFound));

        // Act
        (_, StubIssueProvider provider) = await RunFoundryChecksPassAsync(repository, checksRuns);

        // Assert
        ChecksVerdictResolved resolved = _dispatcher.DispatchedEvents.OfType<ChecksVerdictResolved>().ShouldHaveSingleItem();
        resolved.ShouldSatisfyAllConditions(
            () => resolved.Outcome.ShouldBe("infrastructure_failed"),
            () => resolved.FailingChecks.ShouldBe(
                [new FailingCheck(".foundry/checks.sh", "could_not_run", null, IsInfrastructureFailure: true)]),
            () => provider.RetriedJobIds.ShouldBeEmpty(),
            () => _dispatcher.DispatchedEvents.OfType<ChecksInfrastructureRetried>().ShouldBeEmpty());
    }

    [Fact]
    public async Task WhenPlanLimitedAndARetryIsOwedOnARedHead_ResolvesStillFailingWithoutRetryingCiJobs()
    {
        // Arrange
        MonitoredRepository repository = SeedPlanLimitedRepository();
        FakeChecksRuns checksRuns = new FakeChecksRuns().Finished(repository.Id, FoundryHead, new ChecksRunResult.Failed(2));
        ChecksPendingIssueInfo issue = BuildChecksPendingIssue() with { OwedChecksRetryHeadSha = FoundryHead };

        // Act
        (_, StubIssueProvider provider) = await RunFoundryChecksPassAsync(repository, checksRuns, issue);

        // Assert
        provider.ShouldSatisfyAllConditions(
            () => provider.RetriedJobIds.ShouldBeEmpty(),
            () => _dispatcher.DispatchedEvents.OfType<ChecksRetried>().ShouldBeEmpty(),
            () => _dispatcher.DispatchedEvents.OfType<ChecksVerdictResolved>().ShouldHaveSingleItem()
                .Outcome.ShouldBe("still_failing"));
    }

    [Fact]
    public async Task WhenPlanLimitedAndTheChecksAreRetriedButNotYetPending_ResolvesTheChecksRunVerdict()
    {
        // Arrange
        MonitoredRepository repository = SeedPlanLimitedRepository();
        FakeChecksRuns checksRuns = new FakeChecksRuns().Finished(repository.Id, FoundryHead, new ChecksRunResult.Failed(1));
        ChecksPendingIssueInfo issue = BuildChecksPendingIssue() with { ChecksRetriedAt = EnteredAt };

        // Act
        await RunFoundryChecksPassAsync(repository, checksRuns, issue, providerChecks: new Checks.Pending());

        // Assert
        _dispatcher.DispatchedEvents.ShouldSatisfyAllConditions(
            () => _dispatcher.DispatchedEvents.OfType<ChecksRetryRestarted>().ShouldBeEmpty(),
            () => _dispatcher.DispatchedEvents.OfType<ChecksVerdictResolved>().ShouldHaveSingleItem()
                .Outcome.ShouldBe("still_failing"));
    }

    [Fact]
    public async Task WhenPlanLimitedAndTheCommitHasNoChecksScript_ResolvesNoneDetectedWithinTheGraceWindow()
    {
        // Arrange
        MonitoredRepository repository = SeedPlanLimitedRepository(mergeWhenChecksPass: true);
        FakeChecksRuns checksRuns = new FakeChecksRuns().Finished(
            repository.Id,
            FoundryHead,
            new ChecksRunResult.NoChecksScript());

        // Act
        await RunFoundryChecksPassAsync(repository, checksRuns, now: EnteredAt.AddSeconds(30));

        // Assert
        _dispatcher.DispatchedEvents.OfType<ChecksVerdictResolved>().ShouldHaveSingleItem()
            .Outcome.ShouldBe("none_detected");
    }

    [Fact]
    public async Task WhenNotPlanLimited_ReadsProviderChecksAndRequestsNoChecksRun()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository();
        FakeChecksRuns checksRuns = new FakeChecksRuns().Finished(repository.Id, FoundryHead, new ChecksRunResult.Failed(1));

        // Act
        (_, StubIssueProvider provider) = await RunFoundryChecksPassAsync(repository, checksRuns);

        // Assert
        provider.ShouldSatisfyAllConditions(
            () => provider.GetChecksCalls.ShouldHaveSingleItem(),
            () => checksRuns.FoundCommits.ShouldBeEmpty(),
            () => checksRuns.Requests.ShouldBeEmpty(),
            () => _dispatcher.DispatchedEvents.OfType<ChecksVerdictResolved>().ShouldHaveSingleItem()
                .Outcome.ShouldBe("passed"));
    }

    private sealed class StubChecksPendingIssueQueries(
        IReadOnlyList<ChecksPendingIssueInfo> checksPendingIssues) : IIssuePollQueries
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
            => Task.FromResult<IReadOnlyList<RebasePendingIssueInfo>>([]);

        public Task<IReadOnlyList<ChecksPendingIssueInfo>> GetChecksPendingIssuesAsync(
            MonitoredRepositoryId repositoryId,
            CancellationToken cancellationToken)
            => Task.FromResult(checksPendingIssues);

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
    }

    private sealed class StubIssueProvider(
        IReadOnlyDictionary<string, Result<Checks>>? checksResults = null,
        IReadOnlyDictionary<int, Result<bool>>? isClosedResults = null,
        IReadOnlyDictionary<string, Result<PullRequestState>>? pullRequestStateResults = null,
        IReadOnlyDictionary<string, long>? ciJobIdsByCheckName = null,
        IReadOnlyDictionary<long, Result>? retryResults = null) : IIssueProvider
    {
        public List<string> MarkReadyCalls { get; } = [];

        public List<string> GetChecksCalls { get; } = [];

        public List<long> RetriedJobIds { get; } = [];

        public Task<Result<CiJobLookup>> ResolveCiJobAsync(
            RepositorySlug slug,
            FailingCheck check,
            CancellationToken cancellationToken)
        {
            CiJobLookup lookup = ciJobIdsByCheckName is not null
                && ciJobIdsByCheckName.TryGetValue(check.Name, out long jobId)
                    ? new CiJobLookup.Found(jobId)
                    : new CiJobLookup.NotACiJob();
            return Task.FromResult(Result<CiJobLookup>.Ok(lookup));
        }

        public Task<Result> RetryCiJobAsync(RepositorySlug slug, long jobId, CancellationToken cancellationToken)
        {
            RetriedJobIds.Add(jobId);
            return Task.FromResult(
                retryResults is not null && retryResults.TryGetValue(jobId, out Result? result) ? result : Result.Ok());
        }

        public Task<Result> MarkPullRequestReadyAsync(
            RepositorySlug slug,
            string pullRequestUrl,
            CancellationToken cancellationToken)
        {
            MarkReadyCalls.Add(pullRequestUrl);
            return Task.FromResult(Result.Ok());
        }

        public Task<Result<IssueListing>> GetIssuesAsync(
            RepositorySlug slug,
            CancellationToken cancellationToken)
            => Task.FromResult(Result<IssueListing>.Ok(new IssueListing([], IsComplete: true)));

        public Task<Result<IReadOnlyList<int>>> GetDependenciesAsync(
            RepositorySlug slug,
            int issueNumber,
            CancellationToken cancellationToken)
            => Task.FromResult(Result<IReadOnlyList<int>>.Ok([]));

        public Task<Result<bool>> IsIssueClosedAsync(
            RepositorySlug slug,
            int issueNumber,
            CancellationToken cancellationToken)
        {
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

            return Task.FromResult(Result<PullRequestState>.Ok(new PullRequestState.Open(CommitSha.From(RedHead), IsDraft: false)));
        }

        public Task<Result<ReviewFeedback>> GetReviewFeedbackAsync(
            RepositorySlug slug,
            string pullRequestUrl,
            DateTimeOffset since,
            PostedCommentIds postedComments,
            CancellationToken cancellationToken)
            => Task.FromResult(Result<ReviewFeedback>.Ok(new ReviewFeedback([], OmittedCommentCount: 0, NewestCommentAt: null)));

        public Task<Result<BranchProtection>> GetBranchProtectionAsync(
            RepositorySlug slug,
            CancellationToken cancellationToken)
            => Task.FromResult(Result<BranchProtection>.Ok(new BranchProtection("main", true, true, true)));


        public Task<Result> ApplyBranchRulesAsync(
            RepositorySlug slug,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Result<bool>> CreateBranchAsync(
            RepositorySlug slug,
            string branchName,
            CancellationToken cancellationToken)
            => Task.FromResult(Result<bool>.Ok(true));

        public Task<Result<bool>> DeleteBranchAsync(
            RepositorySlug slug, string branchName, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Result<MergeRequestByBranch>> GetMergeRequestByBranchAsync(
            RepositorySlug slug,
            string branchName,
            CommitSha? publishedHead,
            CancellationToken cancellationToken)
            => Task.FromResult(Result<MergeRequestByBranch>.Ok(new MergeRequestByBranch(MergeRequestPresence.None, null)));

        public Task<Result<BranchCommitSummary>> GetBranchCommitSummaryAsync(
            RepositorySlug slug,
            string branchName,
            CancellationToken cancellationToken)
            => Task.FromResult(Result<BranchCommitSummary>.Fail(new Error("Provider.NoCommit", "No commit found")));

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
            if (checksResults is not null && checksResults.TryGetValue(pullRequestUrl, out Result<Checks>? result))
            {
                return Task.FromResult(result);
            }

            return Task.FromResult(Result<Checks>.Ok(new Checks.NoneDetected()));
        }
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
            => Task.CompletedTask;
    }

    private sealed class NullEligibilityEvaluator : IRepositoryEligibilityEvaluator
    {
        public Task EvaluateFullyAndStoreAsync(
            MonitoredRepository repo,
            DateTimeOffset now,
            CancellationToken cancellationToken)
            => Task.CompletedTask;

        public Task EvaluateBranchRulesAndStoreAsync(
            MonitoredRepository repo,
            CancellationToken cancellationToken)
            => Task.CompletedTask;
    }
}
