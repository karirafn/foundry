using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Domain.Events;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.CredentialResolution;
using Foundry.Modules.Monitoring.Features.Eligibility;
using Foundry.Modules.Monitoring.Features.Providers;
using Foundry.Modules.Monitoring.Features.Providers.Checks;
using Foundry.Modules.Monitoring.Features.Providers.Comments;
using Foundry.Modules.Monitoring.Features.Providers.Feedback;
using Foundry.Modules.Monitoring.Features.Polling;
using Foundry.Modules.Monitoring.Features.Webhooks.Nudges;
using Foundry.Modules.Settings.Contracts;
using Foundry.Modules.Settings.Contracts.Queries;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Features.Polling.MonitoringServiceTests;

public sealed class ExecuteTickAsync : IAsyncDisposable
{
    private readonly SqliteConnection _connection;

    private static readonly DateTimeOffset Now = new(2026, 5, 27, 12, 0, 0, TimeSpan.Zero);

    private static RepositorySlug ValidSlug(string slug) =>
        RepositorySlug.Create(slug).ValueOrThrow();

    public ExecuteTickAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        // Initialize the schema via a transient context
        using FoundryDbContext setup = CreateDbContext();
        setup.Database.EnsureCreated();
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _connection.DisposeAsync();
    }

    private FoundryDbContext CreateDbContext()
    {
        DbContextOptions<FoundryDbContext> options = new DbContextOptionsBuilder<FoundryDbContext>()
            .UseSqlite(_connection)
            .Options;
        return new FoundryDbContext(options);
    }

    private static MonitoringService BuildService(ServiceProvider serviceProvider)
    {
        IServiceScopeFactory scopeFactory = serviceProvider.GetRequiredService<IServiceScopeFactory>();

        // Steady state: the startup catch-up is covered by WebhookBackstop's catch-up tests.
        return new MonitoringService(
            scopeFactory,
            NullLogger<MonitoringService>.Instance)
        {
            StartupCatchUpPending = false,
        };
    }

    private ServiceProvider BuildServiceProvider(
        IIssueProviderFactory providerFactory,
        IGlobalSettingsQueries? settingsQueries = null,
        ICredentialResolver? credentialResolver = null,
        IDomainEventDispatcher? domainEventDispatcher = null)
    {
        SqliteConnection connection = _connection;

        ServiceCollection services = new();

        // Register as scoped so that MonitoringService and RepositoryPoller share the same
        // DbContext instance within a single tick scope — required for entity change tracking.
        services.AddScoped<FoundryDbContext>(_ =>
        {
            DbContextOptions<FoundryDbContext> options = new DbContextOptionsBuilder<FoundryDbContext>()
                .UseSqlite(connection)
                .Options;
            return new FoundryDbContext(options);
        });
        services.AddScoped<DbContext>(sp => sp.GetRequiredService<FoundryDbContext>());

        services.AddLogging();
        services.AddScoped<IIssueQueries, StubIssueQueries>();
        if (domainEventDispatcher is not null)
        {
            services.AddScoped(_ => domainEventDispatcher);
        }
        else
        {
            services.AddScoped<IDomainEventDispatcher, NullDomainEventDispatcher>();
        }
        services.AddScoped<IIntegrationEventDispatcher, NullIntegrationEventDispatcher>();
        services.AddScoped<IRepositoryEligibilityEvaluator, NullRepositoryEligibilityEvaluator>();
        services.AddScoped<IIssueProviderFactory>(_ => providerFactory);

        if (credentialResolver is not null)
        {
            services.AddScoped<ICredentialResolver>(_ => credentialResolver);
        }
        else
        {
            services.AddScoped<ICredentialResolver, CredentialResolver>();
        }

        services.AddSingleton(new WebhookNudgeQueue(NullLogger<WebhookNudgeQueue>.Instance));
        services.AddScoped<PostedCommentRegistry>();
        services.AddScoped<BranchRuleEnforcer>();
        services.AddSingleton<Foundry.UnitTests.Fakes.Workers.FakeChecksRuns>();
        services.AddSingleton<Foundry.Modules.Workers.Contracts.Queries.IChecksRunQueries>(sp => sp.GetRequiredService<Foundry.UnitTests.Fakes.Workers.FakeChecksRuns>());
        services.AddSingleton<Foundry.Modules.Workers.Contracts.Commands.IChecksRunner>(sp => sp.GetRequiredService<Foundry.UnitTests.Fakes.Workers.FakeChecksRuns>());
        services.AddScoped<RepositoryPoller>();

        // Default: poll interval of 30 seconds (mirrors GlobalSettings default).
        IGlobalSettingsQueries queries = settingsQueries ?? new StubSettingsQueries(30);
        services.AddScoped<IGlobalSettingsQueries>(_ => queries);

        return services.BuildServiceProvider();
    }

    private async Task<MonitoredRepositoryId> SeedActiveRepoAsync(string slug = "owner/repo", string? token = "ghp_test_token")
    {
        await using FoundryDbContext db = CreateDbContext();

        RepositorySlug repoSlug = ValidSlug(slug);
        GitHubCredential account = GitHubCredential.Create(AccountName.Create("my-org").ValueOrThrow(), token is null ? null : new IssuedToken(token, new TokenExpiry.NotChecked()), BaseUrl.Create("https://github.com").ValueOrThrow());
        account.SetNamespaces([Namespace.Create(repoSlug.Owner).ValueOrThrow()]);
        db.Set<Credential>().Add(account);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        MonitoredRepository repo = MonitoredRepository.Create(repoSlug, "github.com", null).ValueOrThrow();
        db.Set<MonitoredRepository>().Add(repo);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        return repo.Id;
    }

    private async Task<(MonitoredRepositoryId RepoId, GitHubCredential Credential)> SeedActiveRepoAndBuildUnreadableCredentialAsync(
        string slug = "owner/repo")
    {
        await using FoundryDbContext db = CreateDbContext();

        RepositorySlug repoSlug = ValidSlug(slug);

        // Seed a regular credential in the DB so the repo can be saved with a covered host.
        // The ICredentialResolver will be replaced in the service provider with a stub that
        // returns an Unreadable credential — the Unreadable state is only reachable at EF
        // materialization time (failed decryption) and cannot be written back to the store.
        GitHubCredential account = GitHubCredential.Create(AccountName.Create("my-org").ValueOrThrow(), new IssuedToken("ghp_placeholder", new TokenExpiry.NotChecked()), BaseUrl.Create("https://github.com").ValueOrThrow());
        account.SetNamespaces([Namespace.Create(repoSlug.Owner).ValueOrThrow()]);
        db.Set<Credential>().Add(account);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        MonitoredRepository repo = MonitoredRepository.Create(repoSlug, "github.com", null).ValueOrThrow();
        db.Set<MonitoredRepository>().Add(repo);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        GitHubCredential unreadableCredential = GitHubCredential.CreateWithUnreadableToken(
            AccountName.Create("my-org").ValueOrThrow(),
            BaseUrl.Create("https://github.com").ValueOrThrow());

        return (repo.Id, unreadableCredential);
    }

    [Fact]
    public async Task WhenActiveRepoDueForPoll_UpdatesLastPolledAt()
    {
        // Arrange
        MonitoredRepositoryId repoId = await SeedActiveRepoAsync();

        using ServiceProvider sp = BuildServiceProvider(new EmptyIssueProviderFactory());
        MonitoringService sut = BuildService(sp);

        // Act
        await sut.ExecuteTickAsync(Now, TestContext.Current.CancellationToken);

        // Assert — read from a fresh context after the scope has completed
        await using FoundryDbContext assertDb = CreateDbContext();
        MonitoredRepository? repo = await assertDb.Set<MonitoredRepository>()
            .FindAsync([repoId], TestContext.Current.CancellationToken);
        repo.ShouldNotBeNull();
        repo.LastPolledAt.ShouldBe(Now);
    }

    private async Task<MonitoredRepositoryId> SeedUnclaimedEligibleRepoAsync(string slug)
    {
        await using FoundryDbContext db = CreateDbContext();

        MonitoredRepository repo = MonitoredRepository.Create(ValidSlug(slug), "github.com", null).ValueOrThrow();
        repo.SetEligibility(new RepositoryEligibility.Eligible());
        db.Set<MonitoredRepository>().Add(repo);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        return repo.Id;
    }

    [Fact]
    public async Task WhenNoAccountCoversRepo_StoresNoCredentialIneligibilityAndSkipsPoll()
    {
        // Arrange
        MonitoredRepositoryId repoId = await SeedUnclaimedEligibleRepoAsync("orphan-org/sub/repo");

        using ServiceProvider sp = BuildServiceProvider(new EmptyIssueProviderFactory());
        MonitoringService sut = BuildService(sp);

        // Act
        await sut.ExecuteTickAsync(Now, TestContext.Current.CancellationToken);

        // Assert
        await using FoundryDbContext assertDb = CreateDbContext();
        MonitoredRepository? repo = await assertDb.Set<MonitoredRepository>()
            .FindAsync([repoId], TestContext.Current.CancellationToken);
        repo.ShouldNotBeNull();
        repo.EligibilityStatus.ShouldBe("ineligible");
        RepositoryEligibility.Ineligible ineligible = repo.Eligibility.ShouldBeOfType<RepositoryEligibility.Ineligible>();
        ineligible.Violations.Select(v => v.Rule).ShouldBe(["no-credential:orphan-org"]);
        repo.LastPolledAt.ShouldBeNull();
    }

    [Fact]
    public async Task WhenNoAccountCoversRepo_DispatchesTheEligibilityChange()
    {
        // Arrange
        MonitoredRepositoryId repoId = await SeedUnclaimedEligibleRepoAsync("orphan-org/repo");
        CapturingDomainEventDispatcher domainEvents = new();

        using ServiceProvider sp = BuildServiceProvider(new EmptyIssueProviderFactory(), domainEventDispatcher: domainEvents);
        MonitoringService sut = BuildService(sp);

        // Act
        await sut.ExecuteTickAsync(Now, TestContext.Current.CancellationToken);

        // Assert
        domainEvents.DispatchedEvents.ShouldBe([new RepositoryEligibilityChanged(repoId)]);
    }

    [Fact]
    public async Task WhenNoAccountCoversRepo_DispatchEligibilityQueryNoLongerReturnsIt()
    {
        // Arrange
        MonitoredRepositoryId repoId = await SeedUnclaimedEligibleRepoAsync("orphan-org/repo");

        using ServiceProvider sp = BuildServiceProvider(new EmptyIssueProviderFactory());
        MonitoringService sut = BuildService(sp);

        // Act
        await sut.ExecuteTickAsync(Now, TestContext.Current.CancellationToken);

        // Assert
        await using FoundryDbContext assertDb = CreateDbContext();
        RepositoryEligibilityQuery query = new(assertDb);
        IReadOnlyList<EligibleRepository> eligible = await query.GetEligibleRepositoriesAsync(
            [repoId.Value],
            TestContext.Current.CancellationToken);
        eligible.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenAccountHasNoToken_RepoLastPolledAtIsNotUpdated()
    {
        // Arrange
        MonitoredRepositoryId repoId = await SeedActiveRepoAsync(token: null);

        using ServiceProvider sp = BuildServiceProvider(new EmptyIssueProviderFactory());
        MonitoringService sut = BuildService(sp);

        // Act
        await sut.ExecuteTickAsync(Now, TestContext.Current.CancellationToken);

        // Assert — poll was skipped, LastPolledAt not updated
        await using FoundryDbContext assertDb = CreateDbContext();
        MonitoredRepository? repo = await assertDb.Set<MonitoredRepository>()
            .FindAsync([repoId], TestContext.Current.CancellationToken);
        repo.ShouldNotBeNull();
        repo.LastPolledAt.ShouldBeNull();
    }

    [Fact]
    public async Task WhenAccountHasUnreadableToken_RepoLastPolledAtIsNotUpdatedAndProviderIsNotConstructed()
    {
        // Arrange — the Unreadable state is produced only at EF materialization time (failed decryption)
        // and cannot be written back to SQLite. Seed a real repo, then inject a stub resolver that
        // returns a credential with an Unreadable token, simulating post-materialization state.
        (MonitoredRepositoryId repoId, GitHubCredential unreadableCredential) =
            await SeedActiveRepoAndBuildUnreadableCredentialAsync();

        StubCredentialResolverWithFixedCredential resolver = new(unreadableCredential);

        using ServiceProvider sp = BuildServiceProvider(
            new ThrowingIssueProviderFactory(),
            credentialResolver: resolver);
        MonitoringService sut = BuildService(sp);

        // Act
        await sut.ExecuteTickAsync(Now, TestContext.Current.CancellationToken);

        // Assert — poll was skipped; LastPolledAt not updated and factory not invoked
        await using FoundryDbContext assertDb = CreateDbContext();
        MonitoredRepository? repo = await assertDb.Set<MonitoredRepository>()
            .FindAsync([repoId], TestContext.Current.CancellationToken);
        repo.ShouldNotBeNull();
        repo.LastPolledAt.ShouldBeNull();
    }

    [Fact]
    public async Task WhenRepoNotDueForPoll_LastPolledAtNotUpdatedAgain()
    {
        // Arrange
        MonitoredRepositoryId repoId = await SeedActiveRepoAsync();

        // Mark as just polled — not due for 30s interval
        await using (FoundryDbContext db = CreateDbContext())
        {
            MonitoredRepository? repo = await db.Set<MonitoredRepository>()
                .FindAsync([repoId], TestContext.Current.CancellationToken);
            repo.ShouldNotBeNull();
            repo.MarkPolled(Now);
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        using ServiceProvider sp = BuildServiceProvider(new EmptyIssueProviderFactory());
        MonitoringService sut = BuildService(sp);

        // Act — tick 1 second later
        await sut.ExecuteTickAsync(Now.AddSeconds(1), TestContext.Current.CancellationToken);

        // Assert — LastPolledAt stays as originally set
        await using FoundryDbContext assertDb = CreateDbContext();
        MonitoredRepository? assertRepo = await assertDb.Set<MonitoredRepository>()
            .FindAsync([repoId], TestContext.Current.CancellationToken);
        assertRepo.ShouldNotBeNull();
        assertRepo.LastPolledAt.ShouldBe(Now);
    }

    [Fact]
    public async Task WhenNoActiveRepos_CompletesWithoutError()
    {
        // Arrange — no repos seeded
        using ServiceProvider sp = BuildServiceProvider(new EmptyIssueProviderFactory());
        MonitoringService sut = BuildService(sp);

        // Act
        Exception? exception = await Record.ExceptionAsync(
            () => sut.ExecuteTickAsync(Now, TestContext.Current.CancellationToken));

        // Assert
        exception.ShouldBeNull();
    }

    [Fact]
    public async Task WhenPollIntervalQueriedPerTick_DueNessReflectsQueryValue()
    {
        // Arrange — seed a repo, mark it polled at Now
        MonitoredRepositoryId repoId = await SeedActiveRepoAsync();

        await using (FoundryDbContext db = CreateDbContext())
        {
            MonitoredRepository? repo = await db.Set<MonitoredRepository>()
                .FindAsync([repoId], TestContext.Current.CancellationToken);
            repo.ShouldNotBeNull();
            repo.MarkPolled(Now);
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        // Act — tick 5 seconds later with a 3-second interval returned by queries
        // (interval < elapsed time, so due for poll)
        StubSettingsQueries queriesReturningShortInterval = new(pollIntervalSeconds: 3);
        using ServiceProvider sp = BuildServiceProvider(
            new EmptyIssueProviderFactory(),
            settingsQueries: queriesReturningShortInterval);
        MonitoringService sut = BuildService(sp);
        await sut.ExecuteTickAsync(Now.AddSeconds(5), TestContext.Current.CancellationToken);

        // Assert — repo was polled because the per-tick interval (3s) elapsed
        await using FoundryDbContext assertDb = CreateDbContext();
        MonitoredRepository? assertRepo = await assertDb.Set<MonitoredRepository>()
            .FindAsync([repoId], TestContext.Current.CancellationToken);
        assertRepo.ShouldNotBeNull();
        assertRepo.LastPolledAt.ShouldBe(Now.AddSeconds(5));
    }

    [Fact]
    public async Task WhenPollIntervalQueriedPerTick_LongIntervalPreventsEarlyPoll()
    {
        // Arrange — seed a repo, mark it polled at Now
        MonitoredRepositoryId repoId = await SeedActiveRepoAsync();

        await using (FoundryDbContext db = CreateDbContext())
        {
            MonitoredRepository? repo = await db.Set<MonitoredRepository>()
                .FindAsync([repoId], TestContext.Current.CancellationToken);
            repo.ShouldNotBeNull();
            repo.MarkPolled(Now);
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        // Act — tick 5 seconds later with a 60-second interval (not due)
        StubSettingsQueries queriesReturningLongInterval = new(pollIntervalSeconds: 60);
        using ServiceProvider sp = BuildServiceProvider(
            new EmptyIssueProviderFactory(),
            settingsQueries: queriesReturningLongInterval);
        MonitoringService sut = BuildService(sp);
        await sut.ExecuteTickAsync(Now.AddSeconds(5), TestContext.Current.CancellationToken);

        // Assert — repo was NOT polled because interval (60s) has not elapsed
        await using FoundryDbContext assertDb = CreateDbContext();
        MonitoredRepository? assertRepo = await assertDb.Set<MonitoredRepository>()
            .FindAsync([repoId], TestContext.Current.CancellationToken);
        assertRepo.ShouldNotBeNull();
        assertRepo.LastPolledAt.ShouldBe(Now);
    }

    private sealed class StubSettingsQueries(int pollIntervalSeconds) : IGlobalSettingsQueries
    {
        public Task<int> GetPollIntervalSecondsAsync(CancellationToken cancellationToken)
            => Task.FromResult(pollIntervalSeconds);

        public Task<TimeSpan> GetAwaitingInputReminderDelayAsync(CancellationToken cancellationToken)
            => Task.FromResult(TimeSpan.FromDays(3));

        public Task<Foundry.Modules.Settings.Contracts.GlobalSettingsSummary?> GetSettingsAsync(
            CancellationToken cancellationToken)
            => Task.FromResult<Foundry.Modules.Settings.Contracts.GlobalSettingsSummary?>(null);

        public Task<int> GetMaxConcurrentAsync(CancellationToken cancellationToken)
            => Task.FromResult(1);

        public Task<int> GetTimeoutMinutesAsync(CancellationToken cancellationToken)
            => Task.FromResult(120);

        public Task<int> GetProbeIntervalMinutesAsync(CancellationToken cancellationToken)
            => Task.FromResult(60);


        public Task<bool> GetAutoResumeOnUsageResetAsync(CancellationToken cancellationToken)
            => Task.FromResult(true);

        public Task<Foundry.Modules.Settings.Contracts.ImageBuildStatus> GetImageBuildStatusAsync(
            CancellationToken cancellationToken)
            => Task.FromResult(Foundry.Modules.Settings.Contracts.ImageBuildStatus.Idle);

        public Task<string> GetWorkerImageTagAsync(CancellationToken cancellationToken)
            => Task.FromResult(string.Empty);

        public Task<bool> GetWorkerImageBuildEnabledAsync(CancellationToken cancellationToken)
            => Task.FromResult(false);

        public Task<bool> GetSelfImprovementEnabledAsync(CancellationToken cancellationToken)
            => Task.FromResult(true);

        public Task<FoundryRepositorySetting> GetFoundryRepositoryIdAsync(CancellationToken cancellationToken)
            => Task.FromResult<FoundryRepositorySetting>(new FoundryRepositorySetting.Unset());

        public Task<IReadOnlyList<string>> GetSettingsAtDefaultAsync(CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<string>>([]);

        public Task<bool> GetNestedDockerEnabledAsync(CancellationToken cancellationToken)
            => Task.FromResult(false);

        public Task<WorkerResourceLimitsSnapshot> GetWorkerResourceLimitsAsync(CancellationToken cancellationToken)
            => Task.FromResult(new WorkerResourceLimitsSnapshot(8192, 2.0, 512));

        public Task<ClaudeCodeSettingsSnapshot> GetClaudeCodeSettingsAsync(CancellationToken cancellationToken)

            => Task.FromResult(new ClaudeCodeSettingsSnapshot([]));

        public Task<IReadOnlyList<string>> GetAllowedProviderHostsAsync(CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<string>>([]);
    }

    private sealed class EmptyIssueProviderFactory : IIssueProviderFactory
    {
        public IIssueProvider CreateProvider(Credential credential, string token)
        {
            return new EmptyIssueProvider();
        }

        private sealed class EmptyIssueProvider : IIssueProvider
        {
            public Task<Result<IssueListing>> GetIssuesAsync(
                RepositorySlug slug,
                CancellationToken cancellationToken)
            {
                return Task.FromResult(Result<IssueListing>.Ok(new IssueListing([], IsComplete: true)));
            }

            public Task<Result<IReadOnlyList<int>>> GetDependenciesAsync(
                RepositorySlug slug,
                int issueNumber,
                CancellationToken cancellationToken)
            {
                return Task.FromResult(Result<IReadOnlyList<int>>.Ok([]));
            }

            public Task<Result<bool>> IsIssueClosedAsync(
                RepositorySlug slug,
                int issueNumber,
                CancellationToken cancellationToken)
            {
                return Task.FromResult(Result<bool>.Ok(false));
            }

            public Task<Result<ReviewFeedback>> GetReviewFeedbackAsync(
                RepositorySlug slug,
                string pullRequestUrl,
                DateTimeOffset since,
                PostedCommentIds postedComments,
                CancellationToken cancellationToken)
            {
                return Task.FromResult(Result<ReviewFeedback>.Ok(new ReviewFeedback([], OmittedCommentCount: 0, NewestCommentAt: null)));
            }

            public Task<Result<BranchProtection>> GetBranchProtectionAsync(
                RepositorySlug slug,
                CancellationToken cancellationToken)
            {
                return Task.FromResult(
                    Result<BranchProtection>.Ok(new BranchProtection("main", false, false, false)));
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
                => Task.FromResult(Result<Checks>.Ok(new Checks.NoneDetected()));
        }
    }

    private sealed class ThrowingIssueProviderFactory : IIssueProviderFactory
    {
        public IIssueProvider CreateProvider(Credential credential, string token)
        {
            throw new InvalidOperationException(
                "IIssueProviderFactory.CreateProvider must not be called when the token is unreadable.");
        }
    }

    private sealed class StubCredentialResolverWithFixedCredential(Credential credential) : ICredentialResolver
    {
        public Task<Credential?> ResolveAsync(string host, RepositorySlug slug, CancellationToken cancellationToken)
            => Task.FromResult<Credential?>(credential);
    }

    private sealed class StubIssueQueries : IIssueQueries
    {
        public Task<IReadOnlyList<AwaitingInputIssueInfo>> GetAwaitingInputIssuesAsync(MonitoredRepositoryId repositoryId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<AwaitingInputIssueInfo>>([]);

        public Task<IReadOnlySet<int>> GetKnownIssueNumbersAsync(
            MonitoredRepositoryId repositoryId,
            CancellationToken cancellationToken)
        {
            return Task.FromResult<IReadOnlySet<int>>(new HashSet<int>());
        }

        public Task<IReadOnlyDictionary<int, IssueSnapshot>> GetIssueSnapshotsAsync(
            MonitoredRepositoryId repositoryId,
            IReadOnlySet<int> issueNumbers,
            CancellationToken cancellationToken)
        {
            return Task.FromResult<IReadOnlyDictionary<int, IssueSnapshot>>(
                new Dictionary<int, IssueSnapshot>());
        }

        public Task<IReadOnlyList<DependencyEdge>> GetDependencyGraphAsync(
            MonitoredRepositoryId repositoryId,
            CancellationToken cancellationToken)
        {
            return Task.FromResult<IReadOnlyList<DependencyEdge>>([]);
        }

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
        {
            return Task.FromResult<IReadOnlyList<ReviewIssueInfo>>([]);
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

        public Task<IReadOnlySet<int>> GetUnpublishedRunIssueNumbersAsync(MonitoredRepositoryId repositoryId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlySet<int>>(new HashSet<int>());

        public Task<IReadOnlySet<int>> GetUntrackableIssueNumbersAsync(
            MonitoredRepositoryId repositoryId,
            CancellationToken cancellationToken)
        {
            return Task.FromResult<IReadOnlySet<int>>(new HashSet<int>());
        }

        public Task<IReadOnlySet<int>> GetDispatchCandidateIssueNumbersAsync(
            MonitoredRepositoryId repositoryId,
            CancellationToken cancellationToken)
        {
            return Task.FromResult<IReadOnlySet<int>>(new HashSet<int>());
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

    private sealed class NullDomainEventDispatcher : IDomainEventDispatcher
    {
        public Task DispatchAsync(IEnumerable<IDomainEvent> events, CancellationToken cancellationToken)
        {
            return Task.CompletedTask;
        }
    }

    private sealed class NullIntegrationEventDispatcher : IIntegrationEventDispatcher
    {
        public Task DispatchAsync(IEnumerable<IIntegrationEvent> events, CancellationToken cancellationToken)
        {
            return Task.CompletedTask;
        }
    }

    private sealed class NullRepositoryEligibilityEvaluator : IRepositoryEligibilityEvaluator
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
