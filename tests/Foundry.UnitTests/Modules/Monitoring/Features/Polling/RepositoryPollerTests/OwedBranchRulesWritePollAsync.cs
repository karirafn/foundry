using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Accounts;
using Foundry.Modules.Monitoring.Features.Accounts.Tokens;
using Foundry.Modules.Monitoring.Features.Eligibility;
using Foundry.Modules.Monitoring.Features.Polling;
using Foundry.Modules.Monitoring.Features.Providers;
using Foundry.Modules.Monitoring.Features.Providers.Checks;
using Foundry.Modules.Monitoring.Features.Providers.Comments;
using Foundry.Modules.Monitoring.Features.Providers.Feedback;
using Foundry.Modules.Monitoring.Features.Webhooks.Nudges;
using Foundry.Modules.Monitoring.Infrastructure.GitHub;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.UnitTests.Fakes.Monitoring;
using Foundry.UnitTests.Fakes.Workers;
using Foundry.UnitTests.Modules.Monitoring.Infrastructure;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Features.Polling.RepositoryPollerTests;

/// <summary>
/// The poll's one automatic branch-rules write, driven through the branch-rules step with the real eligibility
/// evaluator and enforcer; only the provider is scripted.
/// </summary>
public sealed class OwedBranchRulesWritePollAsync : IAsyncDisposable
{
    private const string AccountToken = "token";

    private static readonly DateTimeOffset Now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    private static readonly BranchProtection Missing = new("main", false, false, false);
    private static readonly BranchProtection Sufficient = new("main", true, true, true);
    private static readonly BranchProtection PlanLimited = BranchProtection.UnavailableOnPlan("main");

    private readonly SqliteConnection _connection;
    private FoundryDbContext _dbContext;

    public OwedBranchRulesWritePollAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();
        _dbContext = NewDbContext();
        _dbContext.Database.EnsureCreated();
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _dbContext.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private FoundryDbContext NewDbContext() =>
        new(new DbContextOptionsBuilder<FoundryDbContext>().UseSqlite(_connection).Options);

    private MonitoredRepository SeedRepository(bool applyBranchRules)
    {
        MonitoredRepository repository = MonitoredRepository.Create(
                RepositorySlug.Create("owner/repo").ValueOrThrow(),
                "github.com",
                pollInterval: null,
                applyBranchRules: applyBranchRules)
            .ValueOrThrow();
        repository.SetWriteProbeVerdict(new WriteProbeVerdict.Granted
        {
            PermissionListVersion = TokenPermissions.VersionFor(ProviderTypes.GitHub),
        });
        _dbContext.Set<MonitoredRepository>().Add(repository);
        _dbContext.SaveChanges();
        return repository;
    }

    private RepositoryPoller BuildPoller(ScriptedBranchRulesProvider provider)
    {
        GitHubCredential account = GitHubCredential.Create(
            AccountName.Create("acct").ValueOrThrow(),
            new IssuedToken(AccountToken, new TokenExpiry.NotChecked()),
            BaseUrl.Create("https://github.com").ValueOrThrow());
        FixedCredentialResolver resolver = new(account);
        ProviderFactory factory = new(provider);
        RepositoryEligibilityEvaluator evaluator = new(
            resolver,
            factory,
            new NeverCalledWriteProber(),
            new FakeGitLabTokenGrantReader(),
            new StubPackageSourceVerdicts(),
            NullLogger<RepositoryEligibilityEvaluator>.Instance);
        BranchRuleEnforcer enforcer = new(evaluator, factory, resolver, NullLogger<BranchRuleEnforcer>.Instance);

        return new RepositoryPoller(
            new NoIssueQueries(),
            _dbContext,
            new NullDomainEventDispatcher(),
            new NullIntegrationEventDispatcher(),
            evaluator,
            enforcer,
            new WebhookNudgeQueue(NullLogger<WebhookNudgeQueue>.Instance),
            new PostedCommentRegistry(_dbContext),
            new FakeChecksRuns(),
            new FakeChecksRuns(),
            NullLogger<RepositoryPoller>.Instance);
    }

    [Fact]
    public async Task WhenAnOptedInPlanLimitedRepositoryIsOfferedRulesItLacks_WritesThemOnceAndIsEligible()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository(applyBranchRules: true);
        ScriptedBranchRulesProvider provider = new(PlanLimited, Missing, Sufficient, Sufficient);
        RepositoryPoller sut = BuildPoller(provider);
        await sut.RunBranchRulesStepAsync(repository, Now, CancellationToken.None);

        // Act
        await sut.RunBranchRulesStepAsync(repository, Now, CancellationToken.None);
        await sut.RunBranchRulesStepAsync(repository, Now, CancellationToken.None);

        // Assert
        repository.ShouldSatisfyAllConditions(
            () => provider.ApplyCalls.ShouldBe(1),
            () => repository.Eligibility.ShouldBeOfType<RepositoryEligibility.Eligible>(),
            () => repository.BranchRulesWriteOwed.ShouldBeFalse());
    }

    [Fact]
    public async Task WhenTheOptInIsOff_WritesNothingAndStaysIneligible()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository(applyBranchRules: false);
        ScriptedBranchRulesProvider provider = new(PlanLimited, Missing);
        RepositoryPoller sut = BuildPoller(provider);
        await sut.RunBranchRulesStepAsync(repository, Now, CancellationToken.None);

        // Act
        await sut.RunBranchRulesStepAsync(repository, Now, CancellationToken.None);

        // Assert
        repository.ShouldSatisfyAllConditions(
            () => provider.ApplyCalls.ShouldBe(0),
            () => repository.Eligibility.ShouldBeOfType<RepositoryEligibility.Ineligible>());
    }

    [Fact]
    public async Task WhenAPersonRemovesTheWrittenRules_WritesNothingAndIsIneligible()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository(applyBranchRules: true);
        ScriptedBranchRulesProvider provider = new(PlanLimited, Missing, Sufficient, Missing);
        RepositoryPoller sut = BuildPoller(provider);
        await sut.RunBranchRulesStepAsync(repository, Now, CancellationToken.None);
        await sut.RunBranchRulesStepAsync(repository, Now, CancellationToken.None);

        // Act
        await sut.RunBranchRulesStepAsync(repository, Now.AddHours(1), CancellationToken.None);

        // Assert
        repository.ShouldSatisfyAllConditions(
            () => provider.ApplyCalls.ShouldBe(1),
            () => repository.Eligibility.ShouldBeOfType<RepositoryEligibility.Ineligible>());
    }

    [Fact]
    public async Task WhenTheWriteIsRefusedForPermission_DoesNotTryAgainAndStaysIneligibleWithTheRefusal()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository(applyBranchRules: true);
        ScriptedBranchRulesProvider provider = new(PlanLimited, Missing, Missing)
        {
            ApplyResult = Result.Fail(BranchRuleWriteErrors.InsufficientPermission("needs Administration")),
        };
        RepositoryPoller sut = BuildPoller(provider);
        await sut.RunBranchRulesStepAsync(repository, Now, CancellationToken.None);
        await sut.RunBranchRulesStepAsync(repository, Now, CancellationToken.None);

        // Act
        await sut.RunBranchRulesStepAsync(repository, Now.AddDays(1), CancellationToken.None);

        // Assert
        repository.ShouldSatisfyAllConditions(
            () => provider.ApplyCalls.ShouldBe(1),
            () => repository.Eligibility.ShouldBeOfType<RepositoryEligibility.Ineligible>(),
            () => repository.BranchRulesWriteRefusedAt.ShouldBe(Now));
    }

    [Fact]
    public async Task WhenTheWriteFailedBeforeARestart_RetriesOnTheFirstPollPastTheCooldown()
    {
        // Arrange
        MonitoredRepository repository = SeedRepository(applyBranchRules: true);
        ScriptedBranchRulesProvider failing = new(PlanLimited, Missing)
        {
            ApplyResult = Result.Fail(GitHubErrors.RateLimitExhausted),
        };
        RepositoryPoller beforeRestart = BuildPoller(failing);
        await beforeRestart.RunBranchRulesStepAsync(repository, Now, CancellationToken.None);
        await beforeRestart.RunBranchRulesStepAsync(repository, Now, CancellationToken.None);

        await _dbContext.DisposeAsync();
        _dbContext = NewDbContext();
        MonitoredRepository reloaded = await _dbContext.Set<MonitoredRepository>().SingleAsync(r => r.Id == repository.Id, TestContext.Current.CancellationToken);
        ScriptedBranchRulesProvider recovered = new(Missing, Missing, Sufficient);
        RepositoryPoller afterRestart = BuildPoller(recovered);

        // Act
        await afterRestart.RunBranchRulesStepAsync(reloaded, Now + MonitoredRepository.WriteProbeCooldown, CancellationToken.None);
        await afterRestart.RunBranchRulesStepAsync(
            reloaded,
            Now + MonitoredRepository.WriteProbeCooldown + TimeSpan.FromSeconds(1),
            CancellationToken.None);

        // Assert
        reloaded.ShouldSatisfyAllConditions(
            () => failing.ApplyCalls.ShouldBe(1),
            () => recovered.ApplyCalls.ShouldBe(1),
            () => reloaded.Eligibility.ShouldBeOfType<RepositoryEligibility.Eligible>(),
            () => reloaded.BranchRulesWriteOwed.ShouldBeFalse());
    }

    private sealed class ProviderFactory(IIssueProvider provider) : IIssueProviderFactory
    {
        public IIssueProvider CreateProvider(Credential credential, string token) => provider;
    }

    /// <summary>Answers each branch-rules read with the next scripted protection and records the writes.</summary>
    private sealed class ScriptedBranchRulesProvider(params BranchProtection[] reads) : IIssueProvider
    {
        private readonly Queue<BranchProtection> _reads = new(reads);

        public Result ApplyResult { get; init; } = Result.Ok();

        public int ApplyCalls { get; private set; }

        public Task<Result<BranchProtection>> GetBranchProtectionAsync(
            RepositorySlug slug, CancellationToken cancellationToken) =>
            Task.FromResult(Result<BranchProtection>.Ok(_reads.Dequeue()));

        public Task<Result> ApplyBranchRulesAsync(RepositorySlug slug, CancellationToken cancellationToken)
        {
            ApplyCalls++;
            return Task.FromResult(ApplyResult);
        }

        public Task<Result<IssueListing>> GetIssuesAsync(RepositorySlug slug, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Result<IReadOnlyList<int>>> GetDependenciesAsync(
            RepositorySlug slug, int issueNumber, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Result<bool>> IsIssueClosedAsync(
            RepositorySlug slug, int issueNumber, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Result<ReviewFeedback>> GetReviewFeedbackAsync(
            RepositorySlug slug, string pullRequestUrl, DateTimeOffset since, PostedCommentIds postedComments, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Result<bool>> CreateBranchAsync(
            RepositorySlug slug, string branchName, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Result<bool>> DeleteBranchAsync(
            RepositorySlug slug, string branchName, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Result<MergeRequestByBranch>> GetMergeRequestByBranchAsync(
            RepositorySlug slug, string branchName, CommitSha? publishedHead, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Result<BranchCommitSummary>> GetBranchCommitSummaryAsync(
            RepositorySlug slug, string branchName, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Result<bool>> CanPushAsync(RepositorySlug slug, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Result<Checks>> GetChecksAsync(
            RepositorySlug slug, string pullRequestUrl, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class NeverCalledWriteProber : IGitHubWriteProber
    {
        public Task<Result<WritePermissionProbeResult>> ProbeWriteAccessAsync(
            Uri apiBaseUrl,
            RepositorySlug slug,
            string token,
            CancellationToken cancellationToken)
            => throw new InvalidOperationException("The write probe is not due.");
    }

    private sealed class NullDomainEventDispatcher : IDomainEventDispatcher
    {
        public Task DispatchAsync(IEnumerable<IDomainEvent> events, CancellationToken cancellationToken)
            => Task.CompletedTask;
    }

    private sealed class NullIntegrationEventDispatcher : IIntegrationEventDispatcher
    {
        public Task DispatchAsync(IEnumerable<IIntegrationEvent> events, CancellationToken cancellationToken)
            => Task.CompletedTask;
    }

    private sealed class NoIssueQueries : IIssueQueries
    {
        public Task<IReadOnlyList<AwaitingInputIssueInfo>> GetAwaitingInputIssuesAsync(MonitoredRepositoryId repositoryId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlySet<int>> GetKnownIssueNumbersAsync(MonitoredRepositoryId repositoryId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyDictionary<int, IssueSnapshot>> GetIssueSnapshotsAsync(
            MonitoredRepositoryId repositoryId, IReadOnlySet<int> issueNumbers, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<DependencyEdge>> GetDependencyGraphAsync(MonitoredRepositoryId repositoryId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<ReviewStepIssueInfo>> GetReviewStepIssuesAsync(MonitoredRepositoryId repositoryId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<QueuedRevisionIssueInfo>> GetQueuedRevisionIssuesAsync(MonitoredRepositoryId repositoryId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<MarkReadyPendingIssueInfo>> GetMarkReadyPendingIssuesAsync(MonitoredRepositoryId repositoryId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<ReviewIssueInfo>> GetReviewIssuesAsync(MonitoredRepositoryId repositoryId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<MergePendingIssueInfo>> GetMergePendingIssuesAsync(MonitoredRepositoryId repositoryId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<MergeQueueIssueInfo>> GetMergeQueueIssuesAsync(MonitoredRepositoryId repositoryId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<RebasePendingIssueInfo>> GetRebasePendingIssuesAsync(MonitoredRepositoryId repositoryId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<ChecksPendingIssueInfo>> GetChecksPendingIssuesAsync(MonitoredRepositoryId repositoryId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlySet<int>> GetUnpublishedRunIssueNumbersAsync(MonitoredRepositoryId repositoryId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlySet<int>> GetUntrackableIssueNumbersAsync(MonitoredRepositoryId repositoryId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlySet<int>> GetDispatchCandidateIssueNumbersAsync(MonitoredRepositoryId repositoryId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<IssueSummary>> GetIssueSummariesAsync(MonitoredRepositoryId? repositoryId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IssueSummary?> GetIssueSummaryAsync(IssueId issueId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Result<IssueDetail>> GetIssueDetailAsync(IssueId issueId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<IssueSummary>> GetActiveIssueSummariesAsync(
            MonitoredRepositoryId? repositoryId, IReadOnlyCollection<string>? states, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<PagedIssues> GetResolvedIssueSummariesAsync(
            MonitoredRepositoryId? repositoryId,
            IReadOnlyCollection<string> states,
            string? cursor,
            int limit,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IssueStateCounts> GetIssueStateCountsAsync(MonitoredRepositoryId? repositoryId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
