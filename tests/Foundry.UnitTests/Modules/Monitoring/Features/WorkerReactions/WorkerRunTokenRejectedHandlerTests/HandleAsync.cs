using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Features;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.AccountTokenChecks;
using Foundry.Modules.Monitoring.Features.CredentialResolution;
using Foundry.Modules.Monitoring.Features.Eligibility;
using Foundry.Modules.Monitoring.Features.PackageSources;
using Foundry.Modules.Monitoring.Features.PackageSources.Probing;
using Foundry.Modules.Monitoring.Features.Polling;
using Foundry.Modules.Monitoring.Features.Providers;
using Foundry.Modules.Monitoring.Features.Providers.Comments;
using Foundry.Modules.Monitoring.Features.Webhooks.Nudges;
using Foundry.Modules.Monitoring.Features.WorkerReactions;
using Foundry.Modules.Monitoring.Infrastructure;
using Foundry.Modules.Monitoring.Infrastructure.GitHub;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.UnitTests.Fakes.Workers;
using Foundry.UnitTests.Modules.Monitoring.Features.Providers.Feedback;
using Foundry.UnitTests.Modules.Monitoring.Infrastructure;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Features.WorkerReactions.WorkerRunTokenRejectedHandlerTests;

public sealed class HandleAsync : IAsyncDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    private readonly SqliteConnection _connection;

    public HandleAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        using FoundryDbContext setup = CreateDbContext();
        setup.Database.EnsureCreated();
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task WhenTheValidAccountsTokenCheckFailsToAuthenticate_MarksTheAccountInvalid()
    {
        // Arrange
        CredentialId accountId = await SeedAccountAsync();
        MonitoredRepositoryId repoId = await SeedRepoAsync();
        FakeAccountTokenValidator validator = new(TokenValidationOutcome.AuthenticationFailed());

        // Act
        await RunHandlerAsync(EventFor(repoId), validator);

        // Assert
        (await LoadAccountAsync(accountId)).TokenValidity.ShouldBe(new TokenValidity.Invalid(Now, Now));
        validator.Calls.ShouldBe(1);
    }

    [Fact]
    public async Task WhenTheAccountIsMarkedInvalid_TheRepositoryShowsCredentialInvalid()
    {
        // Arrange
        await SeedAccountAsync();
        MonitoredRepositoryId repoId = await SeedRepoAsync();
        FakeAccountTokenValidator validator = new(TokenValidationOutcome.AuthenticationFailed());

        // Act
        await RunHandlerAsync(EventFor(repoId), validator);

        // Assert
        (await LoadRepoAsync(repoId)).Eligibility.ShouldBeOfType<RepositoryEligibility.Ineligible>()
            .Violations.Select(v => v.Rule).ShouldBe([EligibilityViolationInfo.CredentialInvalidRule]);
    }

    [Fact]
    public async Task WhenTheValidAccountsTokenStillAuthenticates_TheAccountStaysValid()
    {
        // Arrange
        CredentialId accountId = await SeedAccountAsync();
        MonitoredRepositoryId repoId = await SeedRepoAsync();
        FakeAccountTokenValidator validator = new(
            TokenValidationOutcome.Authenticated("octocat", new TokenExpiry.NotChecked()));

        // Act
        await RunHandlerAsync(EventFor(repoId), validator);

        // Assert
        (await LoadAccountAsync(accountId)).TokenValidity.ShouldBeOfType<TokenValidity.Valid>();
        (await LoadRepoAsync(repoId)).Eligibility.ShouldBeOfType<RepositoryEligibility.Eligible>();
        validator.Calls.ShouldBe(1);
    }

    [Fact]
    public async Task WhenTheAccountIsAlreadyInvalid_MakesNoProviderCall()
    {
        // Arrange
        DateTimeOffset detectedAt = Now.AddMinutes(-3);
        CredentialId accountId = await SeedAccountAsync(invalidSince: detectedAt);
        MonitoredRepositoryId repoId = await SeedRepoAsync();
        FakeAccountTokenValidator validator = new(TokenValidationOutcome.AuthenticationFailed());

        // Act
        await RunHandlerAsync(EventFor(repoId), validator);

        // Assert
        validator.Calls.ShouldBe(0);
        (await LoadAccountAsync(accountId)).TokenValidity.ShouldBe(new TokenValidity.Invalid(detectedAt, detectedAt));
    }

    [Fact]
    public async Task WhenTheRepositoryIsNotMonitored_MakesNoProviderCall()
    {
        // Arrange
        CredentialId accountId = await SeedAccountAsync();
        FakeAccountTokenValidator validator = new(TokenValidationOutcome.AuthenticationFailed());

        // Act
        await RunHandlerAsync(EventFor(MonitoredRepositoryId.New()), validator);

        // Assert
        validator.Calls.ShouldBe(0);
        (await LoadAccountAsync(accountId)).TokenValidity.ShouldBeOfType<TokenValidity.Valid>();
    }

    [Fact]
    public async Task WhenNoAccountCoversTheRepository_MakesNoProviderCall()
    {
        // Arrange
        MonitoredRepositoryId repoId = await SeedRepoAsync();
        FakeAccountTokenValidator validator = new(TokenValidationOutcome.AuthenticationFailed());

        // Act
        await RunHandlerAsync(EventFor(repoId), validator);

        // Assert
        validator.Calls.ShouldBe(0);
    }

    private static WorkerRunTokenRejected EventFor(MonitoredRepositoryId id) => new(WorkerRunId.New(), id.Value);

    private async Task RunHandlerAsync(WorkerRunTokenRejected @event, FakeAccountTokenValidator validator)
    {
        await using ServiceProvider services = BuildServiceProvider(validator);
        await using AsyncServiceScope scope = services.CreateAsyncScope();
        WorkerRunTokenRejectedHandler sut = ActivatorUtilities.CreateInstance<WorkerRunTokenRejectedHandler>(
            scope.ServiceProvider);

        await sut.HandleAsync(@event, TestContext.Current.CancellationToken);
    }

    private FoundryDbContext CreateDbContext() =>
        new(new DbContextOptionsBuilder<FoundryDbContext>().UseSqlite(_connection).Options);

    private async Task<CredentialId> SeedAccountAsync(DateTimeOffset? invalidSince = null)
    {
        await using FoundryDbContext db = CreateDbContext();
        GitHubCredential account = GitHubCredential.Create(
            AccountName.Create("my-org").ValueOrThrow(),
            new IssuedToken(string.Concat("ghp_", "test_token"), new TokenExpiry.NotChecked()),
            BaseUrl.Create("https://github.com").ValueOrThrow());
        account.SetNamespaces([Namespace.Create("owner").ValueOrThrow()]);

        if (invalidSince is { } since)
        {
            account.MarkTokenInvalid(since);
        }

        db.Set<Credential>().Add(account);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return account.Id;
    }

    private async Task<MonitoredRepositoryId> SeedRepoAsync()
    {
        await using FoundryDbContext db = CreateDbContext();
        MonitoredRepository repo = MonitoredRepository.Create(
            RepositorySlug.Create("owner/repo").ValueOrThrow(),
            "github.com",
            null).ValueOrThrow();
        repo.SetWriteProbeVerdict(new WriteProbeVerdict.Granted());
        repo.SetEligibility(new RepositoryEligibility.Eligible());
        db.Set<MonitoredRepository>().Add(repo);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return repo.Id;
    }

    private async Task<Credential> LoadAccountAsync(CredentialId id)
    {
        await using FoundryDbContext db = CreateDbContext();
        return await db.Set<Credential>().SingleAsync(c => c.Id == id, TestContext.Current.CancellationToken);
    }

    private async Task<MonitoredRepository> LoadRepoAsync(MonitoredRepositoryId id)
    {
        await using FoundryDbContext db = CreateDbContext();
        return await db.Set<MonitoredRepository>().SingleAsync(r => r.Id == id, TestContext.Current.CancellationToken);
    }

    private ServiceProvider BuildServiceProvider(FakeAccountTokenValidator validator)
    {
        SqliteConnection connection = _connection;
        ServiceCollection services = new();

        services.AddScoped<FoundryDbContext>(_ => new FoundryDbContext(
            new DbContextOptionsBuilder<FoundryDbContext>().UseSqlite(connection).Options));
        services.AddScoped<DbContext>(sp => sp.GetRequiredService<FoundryDbContext>());
        services.AddLogging();
        services.AddSingleton<TimeProvider>(new FakeTimeProvider(Now));
        services.AddScoped<IIssuePollQueries>(sp =>
            new IssuePollQueries(sp.GetRequiredService<DbContext>(), new NullGlobalSettingsQueries()));
        services.AddScoped<IDomainEventDispatcher, NullDomainEventDispatcher>();
        services.AddScoped<IIntegrationEventDispatcher, NullIntegrationEventDispatcher>();
        services.AddScoped<IIssueProviderFactory, NoProviderFactory>();
        services.AddScoped<IGitHubWriteProber, NoWriteProber>();
        services.AddScoped<IGitLabTokenGrantReader, FakeGitLabTokenGrantReader>();
        services.AddScoped<IRepositoryEligibilityEvaluator, RepositoryEligibilityEvaluator>();
        services.AddScoped<IPackageSourceVerdicts, PackageSourceVerdicts>();
        services.AddScoped<ICredentialResolver, CredentialResolver>();
        services.AddScoped<IAccountTokenValidator>(_ => validator);
        services.AddScoped<AccountTokenVerdicts>();
        services.AddSingleton(new WebhookNudgeQueue(NullLogger<WebhookNudgeQueue>.Instance));
        services.AddScoped<PostedCommentRegistry>();
        services.AddScoped<BranchRuleEnforcer>();
        services.AddSingleton<Foundry.UnitTests.Fakes.Workers.FakeChecksRuns>();
        services.AddSingleton<Foundry.Modules.Workers.Contracts.Queries.IChecksRunQueries>(sp => sp.GetRequiredService<Foundry.UnitTests.Fakes.Workers.FakeChecksRuns>());
        services.AddSingleton<Foundry.Modules.Workers.Contracts.Commands.IChecksRunner>(sp => sp.GetRequiredService<Foundry.UnitTests.Fakes.Workers.FakeChecksRuns>());
        services.AddScoped<RepositoryPoller>();

        return services.BuildServiceProvider();
    }

    private sealed class FakeAccountTokenValidator(TokenValidationOutcome outcome) : IAccountTokenValidator
    {
        public int Calls { get; private set; }

        public Task<Result<TokenValidationOutcome>> ValidateAsync(
            Credential credential,
            string token,
            CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(Result<TokenValidationOutcome>.Ok(outcome));
        }
    }

    // The handler re-evaluates eligibility only for an account it just marked Invalid, which makes no provider call.
    private sealed class NoProviderFactory : IIssueProviderFactory
    {
        public IIssueProvider CreateProvider(Credential credential, string token) =>
            throw new InvalidOperationException("The handler must not call the provider beyond the token check.");
    }

    private sealed class NoWriteProber : IGitHubWriteProber
    {
        public Task<Result<WritePermissionProbeResult>> ProbeWriteAccessAsync(
            Uri apiBaseUrl,
            RepositorySlug slug,
            string token,
            CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The handler must not probe write access.");
    }

    private sealed class NullDomainEventDispatcher : IDomainEventDispatcher
    {
        public Task DispatchAsync(IEnumerable<IDomainEvent> events, CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }

    private sealed class NullIntegrationEventDispatcher : IIntegrationEventDispatcher
    {
        public Task DispatchAsync(IEnumerable<IIntegrationEvent> events, CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }
}
