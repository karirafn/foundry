using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Domain.Services;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Accounts;
using Foundry.Modules.Monitoring.Features.Accounts.Rotation;
using Foundry.Modules.Monitoring.Features.Accounts.Tokens;
using Foundry.Modules.Monitoring.Features.CredentialResolution;
using Foundry.Modules.Monitoring.Features.Eligibility;
using Foundry.Modules.Monitoring.Features.NamespaceDerivation;
using Foundry.Modules.Monitoring.Features.Providers;
using Foundry.Modules.Monitoring.Features.Repositories;
using Foundry.Modules.Monitoring.Features.Repositories.Claims;
using Foundry.Modules.Monitoring.Infrastructure;
using Foundry.Modules.Monitoring.Infrastructure.GitHub;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.UnitTests.Fakes.Monitoring;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Features.Repositories.Claims.GitHubClaimSweepServiceTests;

public sealed class SweepAsync : IAsyncDisposable
{
    private const string GitHubUrl = "https://github.com";
    private const string GitHubHost = "github.com";

    private const string Token = "github_pat_" + "account";
    private const string OrgToken = "github_pat_" + "org";

    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _services;
    private readonly ScriptedNamespaceDeriver _deriver = new();
    private readonly RecordingEligibilityEvaluator _evaluator = new();
    private readonly CapturingLogger<GitHubClaimSweepService> _logger = new();
    private int _nextPosition;

    public SweepAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        ServiceCollection services = new();
        services.AddDbContext<FoundryDbContext>(options => options.UseSqlite(_connection));
        services.AddScoped<DbContext>(sp => sp.GetRequiredService<FoundryDbContext>());
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddScoped<ICredentialResolver, CredentialResolver>();
        services.AddScoped<UnclaimedRepositories>();
        services.AddSingleton<INamespaceDeriver>(_deriver);
        services.AddSingleton<IRepositoryEligibilityEvaluator>(_evaluator);
        services.AddScoped<IDomainEventDispatcher, NullDomainEventDispatcher>();
        services.AddScoped<RepositoryEligibilityDiffer>();
        services.AddScoped<CredentialRotationService>();
        services.AddScoped<ClaimRecheck>();
        _services = services.BuildServiceProvider();

        using IServiceScope scope = _services.CreateScope();
        scope.ServiceProvider.GetRequiredService<FoundryDbContext>().Database.EnsureCreated();
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _services.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private GitHubClaimSweepService BuildSut() =>
        new(_services.GetRequiredService<IServiceScopeFactory>(), _logger);

    private async Task SeedAsync(Action<FoundryDbContext> seed)
    {
        await using AsyncServiceScope scope = _services.CreateAsyncScope();
        FoundryDbContext dbContext = scope.ServiceProvider.GetRequiredService<FoundryDbContext>();
        seed(dbContext);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private Task SeedRepositoryAsync(string host, string slug) =>
        SeedAsync(db => db.Set<MonitoredRepository>().Add(MonitoredRepository.Create(
            RepositorySlug.Create(slug).ValueOrThrow(),
            host,
            null,
            _nextPosition++).ValueOrThrow()));

    private async Task<Guid> SeedGitHubAccountAsync(string name, params string[] namespaces) =>
        await SeedGitHubAccountOnAsync(GitHubUrl, name, namespaces);

    private async Task<Guid> SeedGitHubAccountOnAsync(string baseUrl, string name, params string[] namespaces)
    {
        GitHubCredential credential = GitHubCredential.Create(
            AccountName.Create(name).ValueOrThrow(),
            new IssuedToken(Token, new TokenExpiry.NotChecked()),
            BaseUrl.Create(baseUrl).ValueOrThrow());
        credential.SetNamespaces(namespaces.Select(ns => Namespace.Create(ns).ValueOrThrow()));
        await SeedAsync(db => db.Set<Credential>().Add(credential));
        return credential.Id.Value;
    }

    private async Task<IReadOnlyList<string>> ClaimsOfAsync(Guid accountId)
    {
        await using AsyncServiceScope scope = _services.CreateAsyncScope();
        Credential credential = await scope.ServiceProvider.GetRequiredService<FoundryDbContext>()
            .Set<Credential>()
            .AsNoTracking()
            .Include(c => c.Namespaces)
            .SingleAsync(c => c.Id == CredentialId.From(accountId), TestContext.Current.CancellationToken);
        return [.. credential.Namespaces.Select(n => n.Value).Order(StringComparer.Ordinal)];
    }

    private static NamespaceDerivationOutcome Derived(params string[] namespaces) =>
        new NamespaceDerivationOutcome.Derived([.. namespaces.Select(ns => Namespace.Create(ns).ValueOrThrow())], []);

    private static (Guid Lower, Guid Higher) Ordered(Guid first, Guid second) =>
        first.CompareTo(second) < 0 ? (first, second) : (second, first);

    [Fact]
    public async Task WhenEveryAccountHasDerived_LaterTicksMakeNoProviderCall()
    {
        // Arrange
        Guid accountId = await SeedGitHubAccountAsync("octocat", "octocat");
        _deriver.Outcomes[accountId] = Derived("octocat");
        GitHubClaimSweepService sut = BuildSut();
        await sut.SweepAsync(TestContext.Current.CancellationToken);

        // Act
        await sut.SweepAsync(TestContext.Current.CancellationToken);

        // Assert
        _deriver.Calls.ShouldBe([accountId]);
    }

    [Fact]
    public async Task WhenADerivationIsUnavailable_RetriesOnlyThatAccountOnTheNextTickAndKeepsItsClaims()
    {
        // Arrange
        Guid unavailable = await SeedGitHubAccountAsync("unavailable", "unavailable");
        Guid derived = await SeedGitHubAccountAsync("derived", "derived");
        _deriver.Outcomes[unavailable] = new NamespaceDerivationOutcome.Unavailable();
        _deriver.Outcomes[derived] = Derived("derived");
        GitHubClaimSweepService sut = BuildSut();
        await sut.SweepAsync(TestContext.Current.CancellationToken);
        _deriver.Calls.Clear();

        // Act
        await sut.SweepAsync(TestContext.Current.CancellationToken);

        // Assert
        _deriver.Calls.ShouldBe([unavailable]);
        (await ClaimsOfAsync(unavailable)).ShouldBe(["unavailable"]);
    }

    [Fact]
    public async Task WhenARetriedAccountDerives_LaterTicksMakeNoProviderCall()
    {
        // Arrange
        Guid accountId = await SeedGitHubAccountAsync("octocat", "octocat");
        _deriver.Outcomes[accountId] = new NamespaceDerivationOutcome.Unavailable();
        GitHubClaimSweepService sut = BuildSut();
        await sut.SweepAsync(TestContext.Current.CancellationToken);
        _deriver.Outcomes[accountId] = Derived("octocat");
        await sut.SweepAsync(TestContext.Current.CancellationToken);
        _deriver.Calls.Clear();

        // Act
        await sut.SweepAsync(TestContext.Current.CancellationToken);

        // Assert
        _deriver.Calls.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenAnAccountThrows_LogsTheErrorRederivesTheRestAndRetriesItOnTheNextTick()
    {
        // Arrange
        (Guid failing, Guid healthy) = Ordered(
            await SeedGitHubAccountAsync("first", "first"),
            await SeedGitHubAccountAsync("second", "second"));
        _deriver.Failing.Add(failing);
        _deriver.Outcomes[healthy] = Derived([.. await ClaimsOfAsync(healthy)]);
        GitHubClaimSweepService sut = BuildSut();

        // Act
        await sut.SweepAsync(TestContext.Current.CancellationToken);
        await sut.SweepAsync(TestContext.Current.CancellationToken);

        // Assert
        _deriver.Calls.ShouldBe([failing, healthy, failing]);
        _logger.Entries.ShouldContain(e => e.Level == LogLevel.Error && e.Message.Contains(failing.ToString()));
    }

    [Fact]
    public async Task RederivesAccountsInIdOrder()
    {
        // Arrange
        Guid[] accountIds =
        [
            await SeedGitHubAccountAsync("a", "a"),
            await SeedGitHubAccountAsync("b", "b"),
            await SeedGitHubAccountAsync("c", "c"),
            await SeedGitHubAccountAsync("d", "d"),
        ];

        // Act
        await BuildSut().SweepAsync(TestContext.Current.CancellationToken);

        // Assert
        _deriver.Calls.ShouldBe([.. accountIds.Order()]);
    }

    [Fact]
    public async Task WhenTwoAccountsDeriveTheSameUnclaimedOwner_TheLowerIdClaimsItAndTheOtherDoesNotSteal()
    {
        // Arrange
        (Guid lower, Guid higher) = Ordered(
            await SeedGitHubAccountAsync("first"),
            await SeedGitHubAccountAsync("second"));
        _deriver.Outcomes[lower] = Derived("shared");
        _deriver.Outcomes[higher] = Derived("shared", "own");

        // Act
        await BuildSut().SweepAsync(TestContext.Current.CancellationToken);

        // Assert
        (await ClaimsOfAsync(lower)).ShouldBe(["shared"]);
        (await ClaimsOfAsync(higher)).ShouldBe(["own"]);
    }

    [Fact]
    public async Task SkipsGitLabAccountsAndIncludesGitHubEnterpriseAccounts()
    {
        // Arrange
        GitLabCredential gitLab = GitLabCredential.Create(
            AccountName.Create("group").ValueOrThrow(),
            new IssuedToken("gitlab-token", new TokenExpiry.NotChecked()),
            BaseUrl.Create("https://gitlab.example.com").ValueOrThrow());
        await SeedAsync(db => db.Set<Credential>().Add(gitLab));
        Guid enterprise = await SeedGitHubAccountOnAsync("https://ghe.example.com", "team", "team");

        // Act
        await BuildSut().SweepAsync(TestContext.Current.CancellationToken);

        // Assert
        _deriver.Calls.ShouldBe([enterprise]);
    }

    [Fact]
    public async Task WhenAnAccountClaimsAnOwnerItsTokenDoesNotReach_DropsTheClaimAndReevaluatesItsRepositories()
    {
        // Arrange
        Guid accountId = await SeedGitHubAccountAsync("octocat", "reached", "unreached");
        await SeedRepositoryAsync(GitHubHost, "reached/repo");
        await SeedRepositoryAsync(GitHubHost, "unreached/repo");
        _deriver.Outcomes[accountId] = Derived("reached");

        // Act
        await BuildSut().SweepAsync(TestContext.Current.CancellationToken);

        // Assert
        (await ClaimsOfAsync(accountId)).ShouldBe(["reached"]);
        _evaluator.Evaluated.ShouldContain("unreached/repo");
    }

    [Fact]
    public async Task WhenASameLoginAccountOverClaimed_CreatingTheCorrectlyScopedAccountIsNoLongerADuplicate()
    {
        // Arrange
        Guid overClaiming = await SeedGitHubAccountAsync("octocat", "user-owner", "org-owner");
        await SeedGitHubAccountAsync("octocat", "other-owner");
        _deriver.Outcomes[overClaiming] = Derived("user-owner");
        _deriver.TokenOutcomes[OrgToken] = new NamespaceDerivationOutcome.Derived(
            [Namespace.Create("org-owner").ValueOrThrow()],
            [new ProviderRepository("org-owner/repo", IsPrivate: true, CanPush: true)]);
        await BuildSut().SweepAsync(TestContext.Current.CancellationToken);

        // Act
        CreateAccount.Outcome result = await CreateOrgScopedAccountAsync();

        // Assert
        (await ClaimsOfAsync(overClaiming)).ShouldBe(["user-owner"]);
        result.ShouldBeOfType<CreateAccount.Outcome.Created>();
    }

    private async Task<CreateAccount.Outcome> CreateOrgScopedAccountAsync()
    {
        await using AsyncServiceScope scope = _services.CreateAsyncScope();
        FoundryDbContext dbContext = scope.ServiceProvider.GetRequiredService<FoundryDbContext>();
        FakeHostAddressResolver resolver = new FakeHostAddressResolver()
            .WithAddresses(GitHubHost, System.Net.IPAddress.Parse("140.82.121.4"));
        CreateAccount.Handler handler = new(
            dbContext,
            new OctocatValidateTokenHandler(),
            _deriver,
            scope.ServiceProvider.GetRequiredService<RepositoryEligibilityDiffer>(),
            new GrantedWriteProber(),
            new ProviderHostGuard(new StubGlobalSettingsQueries(allowedHosts: []), resolver),
            TimeProvider.System,
            new NullDomainEventDispatcher());

        return await handler.HandleAsync(
            new CreateAccount.Command("github", GitHubUrl, OrgToken),
            TestContext.Current.CancellationToken);
    }

    private sealed class ScriptedNamespaceDeriver : INamespaceDeriver
    {
        public Dictionary<Guid, NamespaceDerivationOutcome> Outcomes { get; } = [];

        public Dictionary<string, NamespaceDerivationOutcome> TokenOutcomes { get; } = [];

        public HashSet<Guid> Failing { get; } = [];

        public List<Guid> Calls { get; } = [];

        public Task<NamespaceDerivationOutcome> DeriveAsync(
            Credential credential,
            CancellationToken cancellationToken)
        {
            if (credential.TokenUsability is TokenUsability.Usable usable
                && TokenOutcomes.TryGetValue(usable.Token, out NamespaceDerivationOutcome? byToken))
            {
                return Task.FromResult(byToken);
            }

            Calls.Add(credential.Id.Value);

            if (Failing.Contains(credential.Id.Value))
            {
                throw new InvalidOperationException("Provider unavailable.");
            }

            return Task.FromResult(
                Outcomes.TryGetValue(credential.Id.Value, out NamespaceDerivationOutcome? outcome)
                    ? outcome
                    : new NamespaceDerivationOutcome.Unavailable());
        }

        public Task<NamespaceDerivationOutcome> DeriveAsync(
            Uri apiBaseUrl,
            string token,
            bool isGitLab,
            CancellationToken cancellationToken) =>
            Task.FromResult(TokenOutcomes[token]);
    }

    private sealed class RecordingEligibilityEvaluator : IRepositoryEligibilityEvaluator
    {
        public List<string> Evaluated { get; } = [];

        public Task EvaluateFullyAndStoreAsync(
            MonitoredRepository repo,
            DateTimeOffset now,
            CancellationToken cancellationToken)
        {
            Evaluated.Add(repo.Slug.FullPath);
            return Task.CompletedTask;
        }

        public Task EvaluateBranchRulesAndStoreAsync(
            MonitoredRepository repo,
            CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }

    private sealed class OctocatValidateTokenHandler
        : IQueryHandler<ValidateToken.Query, ValidateToken.Response>
    {
        public Task<Result<ValidateToken.Response>> HandleAsync(
            ValidateToken.Query query,
            CancellationToken cancellationToken) =>
            Task.FromResult(Result<ValidateToken.Response>.Ok(new ValidateToken.Response(
                Kind: ValidateToken.Kinds.Authenticated,
                AccountName: "octocat",
                MissingScopes: [],
                DetectedProvider: null,
                Expiry: new TokenExpiry.NotChecked(),
                TokenExpiry: new TokenExpirySummary("notChecked", null),
                WrongKind: null,
                NotAllowed: [],
                BroadReach: [])));
    }

    private sealed class GrantedWriteProber : IGitHubWriteProber
    {
        public Task<Result<WritePermissionProbeResult>> ProbeWriteAccessAsync(
            Uri apiBaseUrl,
            RepositorySlug slug,
            string token,
            CancellationToken cancellationToken) =>
            Task.FromResult(Result<WritePermissionProbeResult>.Ok(new WritePermissionProbeResult.Granted()));
    }
}
