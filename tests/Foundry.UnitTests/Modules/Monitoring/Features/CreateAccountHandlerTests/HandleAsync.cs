using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Domain.Events;
using Foundry.Modules.Monitoring.Domain.Services;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Eligibility;
using Foundry.Modules.Monitoring.Features.NamespaceDerivation;
using Foundry.Modules.Monitoring.Features.Providers;
using Foundry.Modules.Monitoring.Features.Accounts;
using Foundry.Modules.Monitoring.Features.Accounts.Rotation;
using Foundry.Modules.Monitoring.Features.Accounts.Tokens;
using Foundry.Modules.Monitoring.Infrastructure;
using Foundry.Modules.Monitoring.Infrastructure.GitHub;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.UnitTests.Fakes.Monitoring;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Features.CreateAccountHandlerTests;

public sealed class HandleAsync : IAsyncDisposable
{
    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;

    public HandleAsync()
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

    private static ProviderHostGuard BuildPassingGuard()
    {
        FakeHostAddressResolver resolver = new FakeHostAddressResolver()
            .WithAddresses("github.com", System.Net.IPAddress.Parse("140.82.121.4"))
            .WithAddresses("gitlab.com", System.Net.IPAddress.Parse("172.65.251.78"));
        StubGlobalSettingsQueries settings = new(allowedHosts: []);
        return new ProviderHostGuard(settings, resolver);
    }

    private CreateAccount.Handler BuildHandler(
        INamespaceDeriver namespaceDeriver,
        IRepositoryEligibilityEvaluator? evaluator = null,
        IGitHubWriteProber? writeProber = null,
        IQueryHandler<ValidateToken.Query, ValidateToken.Response>? validateToken = null,
        ProviderHostGuard? hostGuard = null,
        IDomainEventDispatcher? domainEventDispatcher = null)
    {
        RepositoryEligibilityDiffer differ = new(
            _dbContext,
            evaluator ?? new NoOpEligibilityEvaluator(),
            new NullDomainEventDispatcher());

        return new CreateAccount.Handler(
            _dbContext,
            validateToken ?? new StubValidateTokenHandler(),
            namespaceDeriver,
            differ,
            writeProber ?? new GrantedWriteProber(),
            hostGuard ?? BuildPassingGuard(),
            TimeProvider.System,
            domainEventDispatcher ?? new NullDomainEventDispatcher());
    }

    [Fact]
    public async Task WhenDeriverReturnsDerived_SetsNamespacesOnCredential()
    {
        // Arrange
        Namespace ns = Namespace.Create("octocat").ValueOrThrow();
        ProviderRepository writableRepo = new("octocat/hello-world", IsPrivate: false, CanPush: true);
        NamespaceDerivationOutcome outcome = new NamespaceDerivationOutcome.Derived([ns], [writableRepo]);
        CreateAccount.Handler handler = BuildHandler(new StubNamespaceDeriver(outcome));
        CreateAccount.Command command = new("github", "https://github.com", "ghp_test");

        // Act
        CreateAccount.Outcome result = await handler.HandleAsync(command, TestContext.Current.CancellationToken);

        // Assert
        CreateAccount.Outcome.Created created = result.ShouldBeOfType<CreateAccount.Outcome.Created>();
        Credential? stored = await _dbContext.Set<Credential>()
            .Include(c => c.Namespaces)
            .FirstOrDefaultAsync(
                c => c.Id == CredentialId.From(created.Value.Credential.Id),
                TestContext.Current.CancellationToken);
        stored.ShouldNotBeNull();
        stored.Namespaces.Count.ShouldBe(1);
        stored.Namespaces.ShouldContain(n => n.Value == "octocat");
    }

    [Fact]
    public async Task WhenTheTokenHasAnExpiry_StoresItAndReturnsItInTheSummary()
    {
        // Arrange
        DateTimeOffset expiresAt = DateTimeOffset.UtcNow.AddDays(10);
        CreateAccount.Handler handler = BuildHandler(
            new StubNamespaceDeriver(new NamespaceDerivationOutcome.Derived([], [])),
            validateToken: new ExpiringValidateTokenHandler(new TokenExpiry.On(expiresAt)));
        CreateAccount.Command command = new("gitlab", "https://gitlab.com", "glpat_test");

        // Act
        CreateAccount.Outcome result = await handler.HandleAsync(command, TestContext.Current.CancellationToken);

        // Assert
        CreateAccount.Outcome.Created created = result.ShouldBeOfType<CreateAccount.Outcome.Created>();
        Credential? stored = await _dbContext.Set<Credential>().AsNoTracking().FirstOrDefaultAsync(
            c => c.Id == CredentialId.From(created.Value.Credential.Id),
            TestContext.Current.CancellationToken);
        created.ShouldSatisfyAllConditions(
            () => created.Value.Credential.TokenExpiry.ShouldBe(new TokenExpirySummary("expiringSoon", expiresAt)),
            () => stored.ShouldNotBeNull().TokenExpiry.ShouldBe(new TokenExpiry.On(expiresAt)));
    }

    [Theory]
    [InlineData("github", "https://github.com", "ghp_test")]
    [InlineData("gitlab", "https://gitlab.com", "glpat_test")]
    public async Task WhenDeriverReturnsUnavailable_RejectsBeforeProbingAndCreatesNoAccount(
        string providerType,
        string baseUrl,
        string token)
    {
        // Arrange
        NeverCalledWriteProber neverCalledProber = new();
        CreateAccount.Handler handler = BuildHandler(
            new StubNamespaceDeriver(new NamespaceDerivationOutcome.Unavailable()),
            writeProber: neverCalledProber);
        CreateAccount.Command command = new(providerType, baseUrl, token);

        // Act
        CreateAccount.Outcome result = await handler.HandleAsync(command, TestContext.Current.CancellationToken);

        // Assert
        CreateAccount.Outcome.Failure failure = result.ShouldBeOfType<CreateAccount.Outcome.Failure>();
        int credentialCount = await _dbContext.Set<Credential>().CountAsync(TestContext.Current.CancellationToken);
        failure.ShouldSatisfyAllConditions(
            () => failure.Error.Code.ShouldBe("Credential.NamespaceDerivationUnavailable"),
            () => neverCalledProber.WasCalled.ShouldBeFalse(),
            () => credentialCount.ShouldBe(0));
    }

    [Fact]
    public async Task WhenGitLabDeriverReturnsNoNamespaces_SetsEmptyNamespaces()
    {
        // Arrange — GitLab skips the write probe entirely; an empty derivation still creates the credential
        NamespaceDerivationOutcome outcome = new NamespaceDerivationOutcome.Derived([], []);
        CreateAccount.Handler handler = BuildHandler(new StubNamespaceDeriver(outcome));
        CreateAccount.Command command = new("gitlab", "https://gitlab.com", "glpat_test");

        // Act
        CreateAccount.Outcome result = await handler.HandleAsync(command, TestContext.Current.CancellationToken);

        // Assert
        CreateAccount.Outcome.Created created = result.ShouldBeOfType<CreateAccount.Outcome.Created>();
        Credential? stored = await _dbContext.Set<Credential>()
            .Include(c => c.Namespaces)
            .FirstOrDefaultAsync(
                c => c.Id == CredentialId.From(created.Value.Credential.Id),
                TestContext.Current.CancellationToken);
        stored.ShouldNotBeNull();
        stored.Namespaces.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenTokenResolvesToSameLoginAsExistingHolder_AndEveryDerivedNamespaceIsCoveredBySiblings_ReturnsDuplicate()
    {
        // Arrange — seed a credential named "octocat" that already claims the "octocat" namespace.
        // The incoming token derives only "octocat" — same-login sibling covers the entire derived set.
        BaseUrl baseUrl = BaseUrl.Create("https://github.com").ValueOrThrow();
        GitHubCredential existing = GitHubCredential.Create(AccountName.Create("octocat").ValueOrThrow(), new IssuedToken("ghp_other", new TokenExpiry.NotChecked()), baseUrl);
        existing.SetNamespaces([Namespace.Create("octocat").ValueOrThrow()]);
        _dbContext.Set<Credential>().Add(existing);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        Namespace ns = Namespace.Create("octocat").ValueOrThrow();
        ProviderRepository writableRepo = new("octocat/hello-world", IsPrivate: false, CanPush: true);
        NamespaceDerivationOutcome outcome = new NamespaceDerivationOutcome.Derived([ns], [writableRepo]);
        CreateAccount.Handler handler = BuildHandler(
            new StubNamespaceDeriver(outcome),
            validateToken: new StubValidateTokenHandler());  // resolves to "octocat"
        CreateAccount.Command command = new("github", "https://github.com", "ghp_new_token");

        // Act
        CreateAccount.Outcome result = await handler.HandleAsync(command, TestContext.Current.CancellationToken);

        // Assert
        CreateAccount.Outcome.Duplicate duplicate = result.ShouldBeOfType<CreateAccount.Outcome.Duplicate>();
        duplicate.Error.Code.ShouldBe(CredentialErrors.DuplicateAccountCode);
    }

    [Fact]
    public async Task WhenTokenResolvesToSameLoginAsExistingHolder_AndDerivedSetIncludesUnclaimedOwner_CreatesAccountClaimingOnlyUnclaimedOwner()
    {
        // Arrange — existing "octocat" credential claims "octocat". New token resolves to "octocat"
        // and derives both "octocat" (claimed by sibling) and "octocat-org" (unclaimed).
        // Criterion 1: account is created claiming only "octocat-org".
        BaseUrl baseUrl = BaseUrl.Create("https://github.com").ValueOrThrow();
        GitHubCredential existing = GitHubCredential.Create(AccountName.Create("octocat").ValueOrThrow(), new IssuedToken("ghp_other", new TokenExpiry.NotChecked()), baseUrl);
        existing.SetNamespaces([Namespace.Create("octocat").ValueOrThrow()]);
        _dbContext.Set<Credential>().Add(existing);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        NamespaceDerivationOutcome outcome = new NamespaceDerivationOutcome.Derived(
            [
                Namespace.Create("octocat").ValueOrThrow(),
                Namespace.Create("octocat-org").ValueOrThrow(),
            ],
            [
                new ProviderRepository("octocat/hello-world", IsPrivate: false, CanPush: true),
                new ProviderRepository("octocat-org/repo", IsPrivate: false, CanPush: true),
            ]);
        CreateAccount.Handler handler = BuildHandler(
            new StubNamespaceDeriver(outcome),
            validateToken: new StubValidateTokenHandler());  // resolves to "octocat"
        CreateAccount.Command command = new("github", "https://github.com", "ghp_new_token");

        // Act
        CreateAccount.Outcome result = await handler.HandleAsync(command, TestContext.Current.CancellationToken);

        // Assert — created, claiming only the unclaimed namespace
        CreateAccount.Outcome.Created created = result.ShouldBeOfType<CreateAccount.Outcome.Created>();
        created.Value.Credential.Namespaces.ShouldContain("octocat-org");
        created.Value.Credential.Namespaces.ShouldNotContain("octocat");
    }

    [Fact]
    public async Task WhenTokenResolvesToSameLoginAsExistingHolder_AndDerivedSetIncludesUnclaimedOwner_DoesNotReturnConflict()
    {
        // Arrange — same setup as the criterion-1 test; verifies criterion 2:
        // no Outcome.Conflict returned for the same-login sibling's namespace.
        BaseUrl baseUrl = BaseUrl.Create("https://github.com").ValueOrThrow();
        GitHubCredential existing = GitHubCredential.Create(AccountName.Create("octocat").ValueOrThrow(), new IssuedToken("ghp_other", new TokenExpiry.NotChecked()), baseUrl);
        existing.SetNamespaces([Namespace.Create("octocat").ValueOrThrow()]);
        _dbContext.Set<Credential>().Add(existing);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        NamespaceDerivationOutcome outcome = new NamespaceDerivationOutcome.Derived(
            [
                Namespace.Create("octocat").ValueOrThrow(),
                Namespace.Create("octocat-org").ValueOrThrow(),
            ],
            [
                new ProviderRepository("octocat/hello-world", IsPrivate: false, CanPush: true),
                new ProviderRepository("octocat-org/repo", IsPrivate: false, CanPush: true),
            ]);
        CreateAccount.Handler handler = BuildHandler(
            new StubNamespaceDeriver(outcome),
            validateToken: new StubValidateTokenHandler());  // resolves to "octocat"
        CreateAccount.Command command = new("github", "https://github.com", "ghp_new_token");

        // Act
        CreateAccount.Outcome result = await handler.HandleAsync(command, TestContext.Current.CancellationToken);

        // Assert — must create successfully (criterion 2: no namespace-conflict outcome)
        result.ShouldBeOfType<CreateAccount.Outcome.Created>();
    }

    [Fact]
    public async Task WhenTakeoverRequestsNamespaceHeldBySameLoginSibling_RejectsWithInvalidTakeover()
    {
        // Arrange — existing "octocat" credential claims "octocat". New token resolves to "octocat"
        // and derives both "octocat" (claimed by sibling) and "octocat-org" (unclaimed).
        // Requesting a takeover of "octocat" (same-login sibling's namespace) must be rejected.
        BaseUrl baseUrl = BaseUrl.Create("https://github.com").ValueOrThrow();
        GitHubCredential existing = GitHubCredential.Create(AccountName.Create("octocat").ValueOrThrow(), new IssuedToken("ghp_other", new TokenExpiry.NotChecked()), baseUrl);
        existing.SetNamespaces([Namespace.Create("octocat").ValueOrThrow()]);
        _dbContext.Set<Credential>().Add(existing);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        NamespaceDerivationOutcome outcome = new NamespaceDerivationOutcome.Derived(
            [
                Namespace.Create("octocat").ValueOrThrow(),
                Namespace.Create("octocat-org").ValueOrThrow(),
            ],
            [
                new ProviderRepository("octocat/hello-world", IsPrivate: false, CanPush: true),
                new ProviderRepository("octocat-org/repo", IsPrivate: false, CanPush: true),
            ]);
        CreateAccount.Handler handler = BuildHandler(
            new StubNamespaceDeriver(outcome),
            validateToken: new StubValidateTokenHandler());  // resolves to "octocat"
        CreateAccount.Command command = new(
            "github",
            "https://github.com",
            "ghp_new_token",
            TakeoverNamespaces: ["octocat"]);

        // Act
        CreateAccount.Outcome result = await handler.HandleAsync(command, TestContext.Current.CancellationToken);

        // Assert — never-steal: same-login sibling's namespace cannot be taken over
        CreateAccount.Outcome.InvalidTakeover invalid = result.ShouldBeOfType<CreateAccount.Outcome.InvalidTakeover>();
        invalid.Invalid.InvalidNamespaces.ShouldContain("octocat");
    }

    [Fact]
    public async Task WhenTakeoverRequestsNamespaceHeldBySameLoginSibling_SiblingRetainsNamespace()
    {
        // Arrange — existing "octocat" credential claims "octocat". New token resolves to "octocat"
        // and derives both "octocat" (claimed by sibling) and "octocat-org" (unclaimed).
        // Requesting a takeover of "octocat" (same-login sibling's namespace) must be rejected
        // and the sibling must retain its namespace claim.
        BaseUrl baseUrl = BaseUrl.Create("https://github.com").ValueOrThrow();
        GitHubCredential existing = GitHubCredential.Create(AccountName.Create("octocat").ValueOrThrow(), new IssuedToken("ghp_other", new TokenExpiry.NotChecked()), baseUrl);
        existing.SetNamespaces([Namespace.Create("octocat").ValueOrThrow()]);
        _dbContext.Set<Credential>().Add(existing);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        NamespaceDerivationOutcome outcome = new NamespaceDerivationOutcome.Derived(
            [
                Namespace.Create("octocat").ValueOrThrow(),
                Namespace.Create("octocat-org").ValueOrThrow(),
            ],
            [
                new ProviderRepository("octocat/hello-world", IsPrivate: false, CanPush: true),
                new ProviderRepository("octocat-org/repo", IsPrivate: false, CanPush: true),
            ]);
        CreateAccount.Handler handler = BuildHandler(
            new StubNamespaceDeriver(outcome),
            validateToken: new StubValidateTokenHandler());  // resolves to "octocat"
        CreateAccount.Command command = new(
            "github",
            "https://github.com",
            "ghp_new_token",
            TakeoverNamespaces: ["octocat"]);

        // Act
        CreateAccount.Outcome result = await handler.HandleAsync(command, TestContext.Current.CancellationToken);

        // Assert — sibling still holds the "octocat" namespace (no CredentialNamespace row deleted)
        Credential? sibling = await _dbContext.Set<Credential>()
            .Include(c => c.Namespaces)
            .FirstOrDefaultAsync(c => c.Id == existing.Id, TestContext.Current.CancellationToken);
        sibling.ShouldNotBeNull();
        sibling.Namespaces.ShouldContain(n => n.Value == "octocat");
    }

    [Fact]
    public async Task WhenTokenDerivedOwnersIntersectDifferentLoginClaims_ReturnsConflict()
    {
        // Arrange — existing credential "other-user" claims "octocat"; incoming token resolves to
        // "octocat" (different login than "other-user") and derives "octocat".
        // Criterion 4: different-login overlap must still return Outcome.Conflict (unchanged).
        BaseUrl baseUrl = BaseUrl.Create("https://github.com").ValueOrThrow();
        GitHubCredential existing = GitHubCredential.Create(AccountName.Create("other-user").ValueOrThrow(), new IssuedToken("ghp_other", new TokenExpiry.NotChecked()), baseUrl);
        existing.SetNamespaces([Namespace.Create("octocat").ValueOrThrow()]);
        _dbContext.Set<Credential>().Add(existing);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        NamespaceDerivationOutcome outcome = new NamespaceDerivationOutcome.Derived(
            [Namespace.Create("octocat").ValueOrThrow()],
            [new ProviderRepository("octocat/hello-world", IsPrivate: false, CanPush: true)]);
        CreateAccount.Handler handler = BuildHandler(
            new StubNamespaceDeriver(outcome),
            validateToken: new StubValidateTokenHandler());  // resolves to "octocat", different from holder "other-user"
        CreateAccount.Command command = new("github", "https://github.com", "ghp_new_token");

        // Act
        CreateAccount.Outcome result = await handler.HandleAsync(command, TestContext.Current.CancellationToken);

        // Assert — namespace conflict, not duplicate (criteria 4)
        CreateAccount.Outcome.Conflict conflict = result.ShouldBeOfType<CreateAccount.Outcome.Conflict>();
        conflict.Conflicts.Count.ShouldBe(1);
        conflict.Conflicts[0].Namespace.ShouldBe("octocat");
    }

    [Fact]
    public async Task WhenNamespaceAlreadyClaimed_AndNoTakeover_ReturnsConflict()
    {
        // Arrange — seed an existing credential that claims "octocat"
        BaseUrl baseUrl = BaseUrl.Create("https://github.com").ValueOrThrow();
        GitHubCredential existing = GitHubCredential.Create(AccountName.Create("other-user").ValueOrThrow(), new IssuedToken("ghp_other", new TokenExpiry.NotChecked()), baseUrl);
        existing.SetNamespaces([Namespace.Create("octocat").ValueOrThrow()]);
        _dbContext.Set<Credential>().Add(existing);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        Namespace ns = Namespace.Create("octocat").ValueOrThrow();
        ProviderRepository writableRepo = new("octocat/hello-world", IsPrivate: false, CanPush: true);
        NamespaceDerivationOutcome outcome = new NamespaceDerivationOutcome.Derived([ns], [writableRepo]);
        CreateAccount.Handler handler = BuildHandler(new StubNamespaceDeriver(outcome));
        CreateAccount.Command command = new("github", "https://github.com", "ghp_test", TakeoverNamespaces: null);

        // Act
        CreateAccount.Outcome result = await handler.HandleAsync(command, TestContext.Current.CancellationToken);

        // Assert
        CreateAccount.Outcome.Conflict conflict = result.ShouldBeOfType<CreateAccount.Outcome.Conflict>();
        conflict.Conflicts.Count.ShouldBe(1);
        conflict.Conflicts[0].ShouldSatisfyAllConditions(
            () => conflict.Conflicts[0].Namespace.ShouldBe("octocat"),
            () => conflict.Conflicts[0].HolderCredentialId.ShouldBe(existing.Id.Value),
            () => conflict.Conflicts[0].HolderName.ShouldBe("other-user"));
    }

    [Fact]
    public async Task WhenTakeoverNamespaceOutsideDerivedSet_ReturnsInvalidTakeover()
    {
        // Arrange — derived set is only "octocat"; requesting takeover of "other-org"
        Namespace ns = Namespace.Create("octocat").ValueOrThrow();
        ProviderRepository writableRepo = new("octocat/hello-world", IsPrivate: false, CanPush: true);
        NamespaceDerivationOutcome outcome = new NamespaceDerivationOutcome.Derived([ns], [writableRepo]);
        CreateAccount.Handler handler = BuildHandler(new StubNamespaceDeriver(outcome));
        CreateAccount.Command command = new(
            "github",
            "https://github.com",
            "ghp_test",
            TakeoverNamespaces: ["other-org"]);

        // Act
        CreateAccount.Outcome result = await handler.HandleAsync(command, TestContext.Current.CancellationToken);

        // Assert
        CreateAccount.Outcome.InvalidTakeover invalid = result.ShouldBeOfType<CreateAccount.Outcome.InvalidTakeover>();
        invalid.Invalid.InvalidNamespaces.ShouldContain("other-org");
    }

    [Fact]
    public async Task WhenGitLabTakeoverRequested_AndNothingDerived_AllRequestedNamespacesAreInvalid()
    {
        // Arrange — GitLab skips the probe; an empty derived set leaves
        // every requested takeover namespace outside it.
        NamespaceDerivationOutcome outcome = new NamespaceDerivationOutcome.Derived([], []);
        CreateAccount.Handler handler = BuildHandler(new StubNamespaceDeriver(outcome));
        CreateAccount.Command command = new(
            "gitlab",
            "https://gitlab.com",
            "glpat_test",
            TakeoverNamespaces: ["org-a"]);

        // Act
        CreateAccount.Outcome result = await handler.HandleAsync(command, TestContext.Current.CancellationToken);

        // Assert
        CreateAccount.Outcome.InvalidTakeover invalid = result.ShouldBeOfType<CreateAccount.Outcome.InvalidTakeover>();
        invalid.Invalid.InvalidNamespaces.ShouldContain("org-a");
    }

    [Fact]
    public async Task WhenValidTakeover_TransfersNamespaceOwnership()
    {
        // Arrange — seed existing credential that owns "octocat"
        BaseUrl baseUrl = BaseUrl.Create("https://github.com").ValueOrThrow();
        GitHubCredential existingHolder = GitHubCredential.Create(AccountName.Create("holder-user").ValueOrThrow(), new IssuedToken("ghp_holder", new TokenExpiry.NotChecked()), baseUrl);
        existingHolder.SetNamespaces([Namespace.Create("octocat").ValueOrThrow()]);
        _dbContext.Set<Credential>().Add(existingHolder);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        Namespace ns = Namespace.Create("octocat").ValueOrThrow();
        ProviderRepository writableRepo = new("octocat/hello-world", IsPrivate: false, CanPush: true);
        NamespaceDerivationOutcome outcome = new NamespaceDerivationOutcome.Derived([ns], [writableRepo]);
        CreateAccount.Handler handler = BuildHandler(new StubNamespaceDeriver(outcome));
        CreateAccount.Command command = new(
            "github",
            "https://github.com",
            "ghp_test",
            TakeoverNamespaces: ["octocat"]);

        // Act
        CreateAccount.Outcome result = await handler.HandleAsync(command, TestContext.Current.CancellationToken);

        // Assert — new credential created, holder lost the namespace
        CreateAccount.Outcome.Created created = result.ShouldBeOfType<CreateAccount.Outcome.Created>();
        created.Value.Credential.Namespaces.ShouldContain("octocat");

        Credential? holder = await _dbContext.Set<Credential>()
            .Include(c => c.Namespaces)
            .FirstOrDefaultAsync(c => c.Id == existingHolder.Id, TestContext.Current.CancellationToken);
        holder.ShouldNotBeNull();
        holder.Namespaces.ShouldNotContain(n => n.Value == "octocat");
    }

    [Fact]
    public async Task WhenPartialTakeover_DerivedSetIncludesOtherHoldersNamespace_NewCredentialOnlyReceivesTakenOverNamespaces()
    {
        // Arrange — credential A holds ns-b and ns-x; user requests takeover of only ns-x;
        // derivation returns [ns-x, ns-b] (both are in the derived set).
        // The new credential must NOT steal ns-b (no takeover requested), so it only gets ns-x.
        BaseUrl baseUrl = BaseUrl.Create("https://github.com").ValueOrThrow();
        GitHubCredential holderA = GitHubCredential.Create(AccountName.Create("holder-a").ValueOrThrow(), new IssuedToken("ghp_holder_a", new TokenExpiry.NotChecked()), baseUrl);
        holderA.SetNamespaces([
            Namespace.Create("ns-b").ValueOrThrow(),
            Namespace.Create("ns-x").ValueOrThrow(),
        ]);
        _dbContext.Set<Credential>().Add(holderA);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        NamespaceDerivationOutcome outcome = new NamespaceDerivationOutcome.Derived(
            [
                Namespace.Create("ns-x").ValueOrThrow(),
                Namespace.Create("ns-b").ValueOrThrow(),
            ],
            [
                new ProviderRepository("ns-x/repo-a", IsPrivate: false, CanPush: true),
                new ProviderRepository("ns-b/repo-b", IsPrivate: false, CanPush: true),
            ]);
        CreateAccount.Handler handler = BuildHandler(new StubNamespaceDeriver(outcome));
        CreateAccount.Command command = new(
            "github",
            "https://github.com",
            "ghp_test",
            TakeoverNamespaces: ["ns-x"]);

        // Act
        CreateAccount.Outcome result = await handler.HandleAsync(command, TestContext.Current.CancellationToken);

        // Assert — new credential gets ns-x only; holder A retains ns-b
        CreateAccount.Outcome.Created created = result.ShouldBeOfType<CreateAccount.Outcome.Created>();
        created.Value.Credential.Namespaces.ShouldContain("ns-x");
        created.Value.Credential.Namespaces.ShouldNotContain("ns-b");

        Credential? holderAfter = await _dbContext.Set<Credential>()
            .Include(c => c.Namespaces)
            .FirstOrDefaultAsync(c => c.Id == holderA.Id, TestContext.Current.CancellationToken);
        holderAfter.ShouldNotBeNull();
        holderAfter.Namespaces.ShouldNotContain(n => n.Value == "ns-x");
        holderAfter.Namespaces.ShouldContain(n => n.Value == "ns-b");
    }

    [Fact]
    public async Task WhenConflictMeanwhileVanishes_ClaimsNormally()
    {
        // Arrange — no other credential claims the namespace; takeover lists it but it's not actually conflicted
        Namespace ns = Namespace.Create("octocat").ValueOrThrow();
        ProviderRepository writableRepo = new("octocat/hello-world", IsPrivate: false, CanPush: true);
        NamespaceDerivationOutcome outcome = new NamespaceDerivationOutcome.Derived([ns], [writableRepo]);
        CreateAccount.Handler handler = BuildHandler(new StubNamespaceDeriver(outcome));
        CreateAccount.Command command = new(
            "github",
            "https://github.com",
            "ghp_test",
            TakeoverNamespaces: ["octocat"]);

        // Act
        CreateAccount.Outcome result = await handler.HandleAsync(command, TestContext.Current.CancellationToken);

        // Assert — no error, credential created normally
        result.ShouldBeOfType<CreateAccount.Outcome.Created>();
    }

    [Fact]
    public async Task WhenTakeoverTransfersPreviouslyEligibleRepo_PriorStatusIsEligible()
    {
        // Arrange — holder owns "octocat"; repo octocat/hello-world was eligible under the holder.
        // After takeover the evaluator marks it eligible again.
        // With correct prior-status snapshotting, prior == current == "eligible" → repo is NOT affected.
        // With the bug (empty priorStatus), prior == "unreachable" != "eligible" → repo IS wrongly affected.
        BaseUrl baseUrl = BaseUrl.Create("https://github.com").ValueOrThrow();
        GitHubCredential holder = GitHubCredential.Create(AccountName.Create("holder-user").ValueOrThrow(), new IssuedToken("ghp_holder", new TokenExpiry.NotChecked()), baseUrl);
        holder.SetNamespaces([Namespace.Create("octocat").ValueOrThrow()]);
        _dbContext.Set<Credential>().Add(holder);

        RepositorySlug slug = RepositorySlug.Create("octocat/hello-world").ValueOrThrow();
        MonitoredRepository repo = MonitoredRepository.Create(slug, "github.com", pollInterval: null).ValueOrThrow();
        repo.SetEligibility(new RepositoryEligibility.Eligible());
        _dbContext.Set<MonitoredRepository>().Add(repo);

        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        ProviderRepository writableRepo = new("octocat/hello-world", IsPrivate: false, CanPush: true);
        NamespaceDerivationOutcome outcome = new NamespaceDerivationOutcome.Derived(
            [Namespace.Create("octocat").ValueOrThrow()],
            [writableRepo]);
        EligibleEvaluator evaluator = new();
        CreateAccount.Handler handler = BuildHandler(new StubNamespaceDeriver(outcome), evaluator);
        CreateAccount.Command command = new(
            "github",
            "https://github.com",
            "ghp_test",
            TakeoverNamespaces: ["octocat"]);

        // Act
        CreateAccount.Outcome result = await handler.HandleAsync(command, TestContext.Current.CancellationToken);

        // Assert — no affected repos because eligible → eligible is not a status change
        CreateAccount.Outcome.Created created = result.ShouldBeOfType<CreateAccount.Outcome.Created>();
        created.Value.AffectedRepositories.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenGitHubProbeReturnsSeveralMissingPermissions_ReturnsFailureNamingEveryLabel()
    {
        // Arrange
        Namespace ns = Namespace.Create("octocat").ValueOrThrow();
        ProviderRepository writableRepo = new("octocat/hello-world", IsPrivate: false, CanPush: true);
        NamespaceDerivationOutcome outcome = new NamespaceDerivationOutcome.Derived([ns], [writableRepo]);
        MissingWriteProber missingProber = new(WritePermission.Administration, WritePermission.Webhooks);
        CreateAccount.Handler handler = BuildHandler(new StubNamespaceDeriver(outcome), writeProber: missingProber);
        CreateAccount.Command command = new("github", "https://github.com", "github" + "_pat_" + "test");

        // Act
        CreateAccount.Outcome result = await handler.HandleAsync(command, TestContext.Current.CancellationToken);

        // Assert
        CreateAccount.Outcome.Failure failure = result.ShouldBeOfType<CreateAccount.Outcome.Failure>();
        failure.Error.Message.ShouldBe(
            "The token is missing the 'Administration (read and write)' and 'Webhooks (read and write)' permissions required by Foundry.");
    }

    [Fact]
    public async Task WhenGitHubProbeReturnsMissingContents_ReturnsFailureNamingPermission()
    {
        // Arrange
        Namespace ns = Namespace.Create("octocat").ValueOrThrow();
        ProviderRepository writableRepo = new("octocat/hello-world", IsPrivate: false, CanPush: true);
        NamespaceDerivationOutcome outcome = new NamespaceDerivationOutcome.Derived([ns], [writableRepo]);
        MissingWriteProber missingProber = new(WritePermission.Contents);
        CreateAccount.Handler handler = BuildHandler(new StubNamespaceDeriver(outcome), writeProber: missingProber);
        CreateAccount.Command command = new("github", "https://github.com", "ghp_test");

        // Act
        CreateAccount.Outcome result = await handler.HandleAsync(command, TestContext.Current.CancellationToken);

        // Assert
        CreateAccount.Outcome.Failure failure = result.ShouldBeOfType<CreateAccount.Outcome.Failure>();
        failure.Error.Code.ShouldBe(CredentialErrors.MissingWritePermissionCode);
        failure.Error.Message.ShouldContain("Contents");
        long credentialCount = await _dbContext.Set<Credential>().LongCountAsync(TestContext.Current.CancellationToken);
        credentialCount.ShouldBe(0);
    }

    [Fact]
    public async Task WhenGitHubProbeReturnsMissingContents_ErrorShowsThePermissionListLabel()
    {
        // Arrange
        Namespace ns = Namespace.Create("octocat").ValueOrThrow();
        ProviderRepository writableRepo = new("octocat/hello-world", IsPrivate: false, CanPush: true);
        NamespaceDerivationOutcome outcome = new NamespaceDerivationOutcome.Derived([ns], [writableRepo]);
        MissingWriteProber missingProber = new(WritePermission.Contents);
        CreateAccount.Handler handler = BuildHandler(new StubNamespaceDeriver(outcome), writeProber: missingProber);
        CreateAccount.Command command = new("github", "https://github.com", "ghp_test");

        // Act
        CreateAccount.Outcome result = await handler.HandleAsync(command, TestContext.Current.CancellationToken);

        // Assert
        CreateAccount.Outcome.Failure failure = result.ShouldBeOfType<CreateAccount.Outcome.Failure>();
        failure.Error.Message.ShouldBe(
            "The token is missing the 'Contents (read and write)' permission required by Foundry.");
    }

    [Fact]
    public async Task WhenGitHubTokenHasNoRepositoriesUnderDerivedNamespace_ReturnsNoNamespaceRepositoriesFailure()
    {
        // Arrange — derived namespace is "octocat" but no writable repos have that prefix
        Namespace ns = Namespace.Create("octocat").ValueOrThrow();
        ProviderRepository unrelatedRepo = new("other-org/repo", IsPrivate: false, CanPush: true);
        NamespaceDerivationOutcome outcome = new NamespaceDerivationOutcome.Derived([ns], [unrelatedRepo]);
        CreateAccount.Handler handler = BuildHandler(new StubNamespaceDeriver(outcome));
        CreateAccount.Command command = new("github", "https://github.com", "ghp_test");

        // Act
        CreateAccount.Outcome result = await handler.HandleAsync(command, TestContext.Current.CancellationToken);

        // Assert
        CreateAccount.Outcome.Failure failure = result.ShouldBeOfType<CreateAccount.Outcome.Failure>();
        failure.Error.Code.ShouldBe(CredentialErrors.NoNamespaceRepositoriesCode);
        long credentialCount = await _dbContext.Set<Credential>().LongCountAsync(TestContext.Current.CancellationToken);
        credentialCount.ShouldBe(0);
    }

    [Fact]
    public async Task WhenGitHubTokenHasEmptyWritableRepositoryList_ReturnsNoNamespaceRepositoriesFailure()
    {
        // Arrange — derivation returns no writable repos at all (zero-repo case)
        Namespace ns = Namespace.Create("octocat").ValueOrThrow();
        NamespaceDerivationOutcome outcome = new NamespaceDerivationOutcome.Derived([ns], []);
        CreateAccount.Handler handler = BuildHandler(new StubNamespaceDeriver(outcome));
        CreateAccount.Command command = new("github", "https://github.com", "ghp_test");

        // Act
        CreateAccount.Outcome result = await handler.HandleAsync(command, TestContext.Current.CancellationToken);

        // Assert
        CreateAccount.Outcome.Failure failure = result.ShouldBeOfType<CreateAccount.Outcome.Failure>();
        failure.Error.Code.ShouldBe(CredentialErrors.NoNamespaceRepositoriesCode);
        long credentialCount = await _dbContext.Set<Credential>().LongCountAsync(TestContext.Current.CancellationToken);
        credentialCount.ShouldBe(0);
    }

    [Fact]
    public async Task WhenGitHubProbeGranted_CreatesCredential()
    {
        // Arrange — simulates a classic PAT whose repo scope makes all three probes return Granted
        Namespace ns = Namespace.Create("octocat").ValueOrThrow();
        ProviderRepository writableRepo = new("octocat/hello-world", IsPrivate: false, CanPush: true);
        NamespaceDerivationOutcome outcome = new NamespaceDerivationOutcome.Derived([ns], [writableRepo]);
        CreateAccount.Handler handler = BuildHandler(
            new StubNamespaceDeriver(outcome),
            writeProber: new GrantedWriteProber());
        CreateAccount.Command command = new("github", "https://github.com", "ghp_classic_test");

        // Act
        CreateAccount.Outcome result = await handler.HandleAsync(command, TestContext.Current.CancellationToken);

        // Assert
        result.ShouldBeOfType<CreateAccount.Outcome.Created>();
        long credentialCount = await _dbContext.Set<Credential>().LongCountAsync(TestContext.Current.CancellationToken);
        credentialCount.ShouldBe(1);
    }

    [Fact]
    public async Task WhenAccountIsCreated_DispatchesCredentialTokenSetAfterTheSave()
    {
        // Arrange
        Namespace ns = Namespace.Create("octocat").ValueOrThrow();
        ProviderRepository writableRepo = new("octocat/hello-world", IsPrivate: false, CanPush: true);
        NamespaceDerivationOutcome outcome = new NamespaceDerivationOutcome.Derived([ns], [writableRepo]);
        CommittedAccountsDispatcher dispatcher = new(_connection);
        CreateAccount.Handler handler = BuildHandler(new StubNamespaceDeriver(outcome), domainEventDispatcher: dispatcher);
        CreateAccount.Command command = new("github", "https://github.com", "ghp_test");

        // Act
        CreateAccount.Outcome result = await handler.HandleAsync(command, TestContext.Current.CancellationToken);

        // Assert — the dispatch saw the new account already committed.
        CreateAccount.Outcome.Created created = result.ShouldBeOfType<CreateAccount.Outcome.Created>();
        dispatcher.ShouldSatisfyAllConditions(
            () => dispatcher.Events.ShouldBe([new CredentialTokenSet(CredentialId.From(created.Value.Credential.Id))]),
            () => dispatcher.AccountCountsAtDispatch.ShouldBe([1]));
    }

    [Fact]
    public async Task WhenAccountIsCreatedByTakeover_DispatchesCredentialTokenSetAfterTheCommit()
    {
        // Arrange
        BaseUrl baseUrl = BaseUrl.Create("https://github.com").ValueOrThrow();
        GitHubCredential existingHolder = GitHubCredential.Create(AccountName.Create("holder-user").ValueOrThrow(), new IssuedToken("holder-token", new TokenExpiry.NotChecked()), baseUrl);
        existingHolder.SetNamespaces([Namespace.Create("octocat").ValueOrThrow()]);
        _dbContext.Set<Credential>().Add(existingHolder);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        Namespace ns = Namespace.Create("octocat").ValueOrThrow();
        ProviderRepository writableRepo = new("octocat/hello-world", IsPrivate: false, CanPush: true);
        NamespaceDerivationOutcome outcome = new NamespaceDerivationOutcome.Derived([ns], [writableRepo]);
        CommittedAccountsDispatcher dispatcher = new(_connection);
        CreateAccount.Handler handler = BuildHandler(new StubNamespaceDeriver(outcome), domainEventDispatcher: dispatcher);
        CreateAccount.Command command = new("github", "https://github.com", "ghp_test", TakeoverNamespaces: ["octocat"]);

        // Act
        CreateAccount.Outcome result = await handler.HandleAsync(command, TestContext.Current.CancellationToken);

        // Assert
        CreateAccount.Outcome.Created created = result.ShouldBeOfType<CreateAccount.Outcome.Created>();
        dispatcher.ShouldSatisfyAllConditions(
            () => dispatcher.Events.ShouldBe([new CredentialTokenSet(CredentialId.From(created.Value.Credential.Id))]),
            () => dispatcher.AccountCountsAtDispatch.ShouldBe([2]));
    }

    private sealed class CommittedAccountsDispatcher(SqliteConnection connection) : IDomainEventDispatcher
    {
        private readonly List<IDomainEvent> _events = [];
        private readonly List<int> _counts = [];

        public IReadOnlyList<IDomainEvent> Events => _events;

        public IReadOnlyList<int> AccountCountsAtDispatch => _counts;

        public async Task DispatchAsync(IEnumerable<IDomainEvent> events, CancellationToken cancellationToken)
        {
            List<IDomainEvent> batch = [.. events];
            if (batch.Count == 0)
            {
                return;
            }

            _events.AddRange(batch);
            await using FoundryDbContext reader = new(
                new DbContextOptionsBuilder<FoundryDbContext>().UseSqlite(connection).Options);
            _counts.Add(await reader.Set<Credential>().CountAsync(cancellationToken));
        }
    }

    [Fact]
    public async Task WhenGitHubProbeTransportFails_BlocksAdd_NothingPersisted()
    {
        // Arrange — transport failure must not silently pass
        Namespace ns = Namespace.Create("octocat").ValueOrThrow();
        ProviderRepository writableRepo = new("octocat/hello-world", IsPrivate: false, CanPush: true);
        NamespaceDerivationOutcome outcome = new NamespaceDerivationOutcome.Derived([ns], [writableRepo]);
        FailingWriteProber failingProber = new();
        CreateAccount.Handler handler = BuildHandler(new StubNamespaceDeriver(outcome), writeProber: failingProber);
        CreateAccount.Command command = new("github", "https://github.com", "ghp_test");

        // Act
        CreateAccount.Outcome result = await handler.HandleAsync(command, TestContext.Current.CancellationToken);

        // Assert
        CreateAccount.Outcome.Failure failure = result.ShouldBeOfType<CreateAccount.Outcome.Failure>();
        failure.Error.Code.ShouldBe(CredentialErrors.WriteAccessVerificationFailedCode);
        long credentialCount = await _dbContext.Set<Credential>().LongCountAsync(TestContext.Current.CancellationToken);
        credentialCount.ShouldBe(0);
    }

    [Fact]
    public async Task WhenGitHubProbeRateLimitFails_ReturnsRateLimitExhaustedFailure()
    {
        // Arrange — AC #7: rate-limit must surface as its own error, not as WriteAccessVerificationFailed
        // and not as MissingWritePermission.
        Namespace ns = Namespace.Create("octocat").ValueOrThrow();
        ProviderRepository writableRepo = new("octocat/hello-world", IsPrivate: false, CanPush: true);
        NamespaceDerivationOutcome outcome = new NamespaceDerivationOutcome.Derived([ns], [writableRepo]);
        RateLimitedWriteProber rateLimitedProber = new();
        CreateAccount.Handler handler = BuildHandler(new StubNamespaceDeriver(outcome), writeProber: rateLimitedProber);
        CreateAccount.Command command = new("github", "https://github.com", "ghp_test");

        // Act
        CreateAccount.Outcome result = await handler.HandleAsync(command, TestContext.Current.CancellationToken);

        // Assert
        CreateAccount.Outcome.Failure failure = result.ShouldBeOfType<CreateAccount.Outcome.Failure>();
        failure.Error.Code.ShouldBe(CredentialErrors.RateLimitExhaustedCode);
        failure.Error.Message.ShouldContain("rate limit");
        long credentialCount = await _dbContext.Set<Credential>().LongCountAsync(TestContext.Current.CancellationToken);
        credentialCount.ShouldBe(0);
    }

    [Fact]
    public async Task WhenGitLabCredential_ProbeSkippedAndCredentialCreated()
    {
        // Arrange — GitLab skips the GitHub write probe entirely
        Namespace ns = Namespace.Create("my-group").ValueOrThrow();
        ProviderRepository writableRepo = new("my-group/project", IsPrivate: false, CanPush: true);
        NamespaceDerivationOutcome outcome = new NamespaceDerivationOutcome.Derived([ns], [writableRepo]);
        NeverCalledWriteProber neverCalledProber = new();
        CreateAccount.Handler handler = BuildHandler(
            new StubNamespaceDeriver(outcome),
            writeProber: neverCalledProber);
        CreateAccount.Command command = new("gitlab", "https://gitlab.com", "glpat_test");

        // Act
        CreateAccount.Outcome result = await handler.HandleAsync(command, TestContext.Current.CancellationToken);

        // Assert — credential created without probe being called
        result.ShouldBeOfType<CreateAccount.Outcome.Created>();
        neverCalledProber.WasCalled.ShouldBeFalse();
    }

    [Fact]
    public async Task WhenAuthenticatedWithMissingScopes_RejectsWithInvalidToken()
    {
        // Arrange
        Namespace ns = Namespace.Create("octocat").ValueOrThrow();
        ProviderRepository writableRepo = new("octocat/hello-world", IsPrivate: false, CanPush: true);
        NamespaceDerivationOutcome outcome = new NamespaceDerivationOutcome.Derived([ns], [writableRepo]);
        CreateAccount.Handler handler = BuildHandler(
            new StubNamespaceDeriver(outcome),
            validateToken: new KindValidateTokenHandler(
                ValidateToken.Kinds.Authenticated,
                AccountName: "octocat",
                MissingScopes: ["repo", "write:packages"]));
        CreateAccount.Command command = new("github", "https://github.com", "ghp_test");

        // Act
        CreateAccount.Outcome result = await handler.HandleAsync(command, TestContext.Current.CancellationToken);

        // Assert
        CreateAccount.Outcome.Failure failure = result.ShouldBeOfType<CreateAccount.Outcome.Failure>();
        failure.Error.Code.ShouldBe(CredentialErrors.InvalidTokenCode);
    }

    [Fact]
    public async Task WhenTheTokenGrantsNotAllowedPermissions_RejectsWithNonConformingToken()
    {
        // Arrange
        Namespace ns = Namespace.Create("octocat").ValueOrThrow();
        ProviderRepository writableRepo = new("octocat/hello-world", IsPrivate: false, CanPush: true);
        NamespaceDerivationOutcome outcome = new NamespaceDerivationOutcome.Derived([ns], [writableRepo]);
        CreateAccount.Handler handler = BuildHandler(
            new StubNamespaceDeriver(outcome),
            validateToken: new KindValidateTokenHandler(
                ValidateToken.Kinds.Authenticated,
                AccountName: "octocat",
                MissingScopes: [],
                NotAllowed: ["delete_project"]));
        CreateAccount.Command command = new("gitlab", "https://gitlab.com", "glpat_test");

        // Act
        CreateAccount.Outcome result = await handler.HandleAsync(command, TestContext.Current.CancellationToken);

        // Assert
        CreateAccount.Outcome.Failure failure = result.ShouldBeOfType<CreateAccount.Outcome.Failure>();
        failure.Error.Code.ShouldBe(CredentialErrors.NonConformingTokenCode);
    }

    [Fact]
    public async Task WhenProviderMismatch_RejectsWithProviderMismatchError()
    {
        // Arrange
        Namespace ns = Namespace.Create("octocat").ValueOrThrow();
        ProviderRepository writableRepo = new("octocat/hello-world", IsPrivate: false, CanPush: true);
        NamespaceDerivationOutcome outcome = new NamespaceDerivationOutcome.Derived([ns], [writableRepo]);
        CreateAccount.Handler handler = BuildHandler(
            new StubNamespaceDeriver(outcome),
            validateToken: new KindValidateTokenHandler(
                ValidateToken.Kinds.ProviderMismatch,
                AccountName: null,
                MissingScopes: [],
                DetectedProvider: "gitlab"));
        CreateAccount.Command command = new("github", "https://github.com", "ghp_test");

        // Act
        CreateAccount.Outcome result = await handler.HandleAsync(command, TestContext.Current.CancellationToken);

        // Assert
        CreateAccount.Outcome.Failure failure = result.ShouldBeOfType<CreateAccount.Outcome.Failure>();
        failure.Error.Code.ShouldBe(CredentialErrors.ProviderMismatchCode);
        failure.Error.Message.ShouldContain("gitlab");
    }

    [Fact]
    public async Task WhenTokenIsOfTheWrongKind_RejectsWithWrongTokenKind()
    {
        // Arrange
        Namespace ns = Namespace.Create("octocat").ValueOrThrow();
        ProviderRepository writableRepo = new("octocat/hello-world", IsPrivate: false, CanPush: true);
        NamespaceDerivationOutcome outcome = new NamespaceDerivationOutcome.Derived([ns], [writableRepo]);
        CreateAccount.Handler handler = BuildHandler(
            new StubNamespaceDeriver(outcome),
            validateToken: new KindValidateTokenHandler(
                ValidateToken.Kinds.WrongTokenKind,
                AccountName: "octocat",
                MissingScopes: []));
        CreateAccount.Command command = new("github", "https://github.com", "ghp_" + "classic");

        // Act
        CreateAccount.Outcome result = await handler.HandleAsync(command, TestContext.Current.CancellationToken);

        // Assert
        CreateAccount.Outcome.Failure failure = result.ShouldBeOfType<CreateAccount.Outcome.Failure>();
        failure.Error.Code.ShouldBe(CredentialErrors.WrongTokenKindCode);
    }

    [Fact]
    public async Task WhenAuthenticationFailed_RejectsWithInvalidToken()
    {
        // Arrange
        Namespace ns = Namespace.Create("octocat").ValueOrThrow();
        ProviderRepository writableRepo = new("octocat/hello-world", IsPrivate: false, CanPush: true);
        NamespaceDerivationOutcome outcome = new NamespaceDerivationOutcome.Derived([ns], [writableRepo]);
        CreateAccount.Handler handler = BuildHandler(
            new StubNamespaceDeriver(outcome),
            validateToken: new KindValidateTokenHandler(
                ValidateToken.Kinds.AuthenticationFailed,
                AccountName: null,
                MissingScopes: []));
        CreateAccount.Command command = new("github", "https://github.com", "ghp_test");

        // Act
        CreateAccount.Outcome result = await handler.HandleAsync(command, TestContext.Current.CancellationToken);

        // Assert
        CreateAccount.Outcome.Failure failure = result.ShouldBeOfType<CreateAccount.Outcome.Failure>();
        failure.Error.Code.ShouldBe(CredentialErrors.InvalidTokenCode);
    }

    [Fact]
    public async Task WhenIdentityUnresolved_RejectsWithUnresolvedIdentity()
    {
        // Arrange
        Namespace ns = Namespace.Create("octocat").ValueOrThrow();
        ProviderRepository writableRepo = new("octocat/hello-world", IsPrivate: false, CanPush: true);
        NamespaceDerivationOutcome outcome = new NamespaceDerivationOutcome.Derived([ns], [writableRepo]);
        CreateAccount.Handler handler = BuildHandler(
            new StubNamespaceDeriver(outcome),
            validateToken: new KindValidateTokenHandler(
                ValidateToken.Kinds.IdentityUnresolved,
                AccountName: null,
                MissingScopes: []));
        CreateAccount.Command command = new("github", "https://github.com", "ghp_test");

        // Act
        CreateAccount.Outcome result = await handler.HandleAsync(command, TestContext.Current.CancellationToken);

        // Assert
        CreateAccount.Outcome.Failure failure = result.ShouldBeOfType<CreateAccount.Outcome.Failure>();
        failure.Error.Code.ShouldBe(CredentialErrors.UnresolvedIdentityCode);
    }

    [Fact]
    public async Task WhenHostNotAllowed_RejectsWithHostGuardError_AndValidateTokenNeverCalled()
    {
        // Arrange — "attacker.example.com" is not in the implicit set and the allowlist is empty
        FakeHostAddressResolver resolver = new FakeHostAddressResolver()
            .WithAddresses("attacker.example.com", System.Net.IPAddress.Parse("93.184.216.34"));
        StubGlobalSettingsQueries settings = new(allowedHosts: []);
        ProviderHostGuard guard = new(settings, resolver);

        SpyValidateTokenHandler spy = new();
        CreateAccount.Handler handler = BuildHandler(
            new StubNamespaceDeriver(new NamespaceDerivationOutcome.Derived([], [])),
            validateToken: spy,
            hostGuard: guard);

        CreateAccount.Command command = new("github", "https://attacker.example.com", "ghp_stolen");

        // Act
        CreateAccount.Outcome result = await handler.HandleAsync(command, TestContext.Current.CancellationToken);

        // Assert
        CreateAccount.Outcome.Failure failure = result.ShouldBeOfType<CreateAccount.Outcome.Failure>();
        failure.Error.Code.ShouldBe("ProviderHost.NotAllowed");
        spy.WasCalled.ShouldBeFalse();
    }

    [Fact]
    public async Task WhenAccountCreatedWithToken_ReturnsTokenStatusPresent()
    {
        // Arrange
        Namespace ns = Namespace.Create("octocat").ValueOrThrow();
        ProviderRepository writableRepo = new("octocat/hello-world", IsPrivate: false, CanPush: true);
        NamespaceDerivationOutcome outcome = new NamespaceDerivationOutcome.Derived([ns], [writableRepo]);
        CreateAccount.Handler handler = BuildHandler(new StubNamespaceDeriver(outcome));
        CreateAccount.Command command = new("github", "https://github.com", "ghp_test");

        // Act
        CreateAccount.Outcome result = await handler.HandleAsync(command, TestContext.Current.CancellationToken);

        // Assert
        CreateAccount.Outcome.Created created = result.ShouldBeOfType<CreateAccount.Outcome.Created>();
        created.Value.Credential.TokenStatus.ShouldBe("present");
    }

    private sealed class ExpiringValidateTokenHandler(TokenExpiry expiry)
        : IQueryHandler<ValidateToken.Query, ValidateToken.Response>
    {
        public Task<Result<ValidateToken.Response>> HandleAsync(
            ValidateToken.Query query,
            CancellationToken cancellationToken)
        {
            ValidateToken.Response response = new(
                Kind: ValidateToken.Kinds.Authenticated,
                AccountName: "alice",
                MissingScopes: [],
                DetectedProvider: null,
                Expiry: expiry,
                TokenExpiry: new TokenExpirySummary("notChecked", null),
                WrongKind: null,
                NotAllowed: [],
                BroadReach: []);
            return Task.FromResult(Result<ValidateToken.Response>.Ok(response));
        }
    }

    private sealed class StubValidateTokenHandler
        : IQueryHandler<ValidateToken.Query, ValidateToken.Response>
    {
        public Task<Result<ValidateToken.Response>> HandleAsync(
            ValidateToken.Query query,
            CancellationToken cancellationToken)
        {
            ValidateToken.Response response = new(
                Kind: ValidateToken.Kinds.Authenticated,
                AccountName: "octocat",
                MissingScopes: [],
                DetectedProvider: null,
                Expiry: new TokenExpiry.NotChecked(),
                TokenExpiry: new TokenExpirySummary("notChecked", null),
                WrongKind: null,
                NotAllowed: [],
                BroadReach: []);
            return Task.FromResult(Result<ValidateToken.Response>.Ok(response));
        }
    }

    private sealed class SpyValidateTokenHandler
        : IQueryHandler<ValidateToken.Query, ValidateToken.Response>
    {
        public bool WasCalled { get; private set; }

        public Task<Result<ValidateToken.Response>> HandleAsync(
            ValidateToken.Query query,
            CancellationToken cancellationToken)
        {
            WasCalled = true;
            ValidateToken.Response response = new(
                Kind: ValidateToken.Kinds.Authenticated,
                AccountName: "octocat",
                MissingScopes: [],
                DetectedProvider: null,
                Expiry: new TokenExpiry.NotChecked(),
                TokenExpiry: new TokenExpirySummary("notChecked", null),
                WrongKind: null,
                NotAllowed: [],
                BroadReach: []);
            return Task.FromResult(Result<ValidateToken.Response>.Ok(response));
        }
    }

    private sealed class KindValidateTokenHandler(
        string kind,
        string? AccountName,
        IReadOnlyList<string> MissingScopes,
        string? DetectedProvider = null,
        IReadOnlyList<string>? NotAllowed = null)
        : IQueryHandler<ValidateToken.Query, ValidateToken.Response>
    {
        public Task<Result<ValidateToken.Response>> HandleAsync(
            ValidateToken.Query query,
            CancellationToken cancellationToken)
        {
            ValidateToken.Response response = new(
                Kind: kind,
                AccountName: AccountName,
                MissingScopes: MissingScopes,
                DetectedProvider: DetectedProvider,
                Expiry: new TokenExpiry.NotChecked(),
                TokenExpiry: new TokenExpirySummary("notChecked", null),
                WrongKind: null,
                NotAllowed: NotAllowed ?? [],
                BroadReach: []);
            return Task.FromResult(Result<ValidateToken.Response>.Ok(response));
        }
    }

    private sealed class StubNamespaceDeriver(NamespaceDerivationOutcome outcome) : INamespaceDeriver
    {
        public Task<NamespaceDerivationOutcome> DeriveAsync(
            Credential credential,
            CancellationToken cancellationToken) =>
            Task.FromResult(outcome);

        public Task<NamespaceDerivationOutcome> DeriveAsync(
            Uri apiBaseUrl,
            string token,
            bool isGitLab,
            CancellationToken cancellationToken) =>
            Task.FromResult(outcome);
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

    private sealed class MissingWriteProber(params WritePermission[] permissions) : IGitHubWriteProber
    {
        public Task<Result<WritePermissionProbeResult>> ProbeWriteAccessAsync(
            Uri apiBaseUrl,
            RepositorySlug slug,
            string token,
            CancellationToken cancellationToken) =>
            Task.FromResult(
                Result<WritePermissionProbeResult>.Ok(new WritePermissionProbeResult.Missing(permissions)));
    }

    private sealed class FailingWriteProber : IGitHubWriteProber
    {
        public Task<Result<WritePermissionProbeResult>> ProbeWriteAccessAsync(
            Uri apiBaseUrl,
            RepositorySlug slug,
            string token,
            CancellationToken cancellationToken) =>
            Task.FromResult(
                Result<WritePermissionProbeResult>.Fail(
                    new Error("GitHub.UnexpectedStatusCode", "Simulated transport failure.")));
    }

    private sealed class RateLimitedWriteProber : IGitHubWriteProber
    {
        public Task<Result<WritePermissionProbeResult>> ProbeWriteAccessAsync(
            Uri apiBaseUrl,
            RepositorySlug slug,
            string token,
            CancellationToken cancellationToken) =>
            Task.FromResult(
                Result<WritePermissionProbeResult>.Fail(GitHubErrors.RateLimitExhausted));
    }

    private sealed class NeverCalledWriteProber : IGitHubWriteProber
    {
        public bool WasCalled { get; private set; }

        public Task<Result<WritePermissionProbeResult>> ProbeWriteAccessAsync(
            Uri apiBaseUrl,
            RepositorySlug slug,
            string token,
            CancellationToken cancellationToken)
        {
            WasCalled = true;
            return Task.FromResult(Result<WritePermissionProbeResult>.Ok(new WritePermissionProbeResult.Granted()));
        }
    }

    private sealed class NoOpEligibilityEvaluator : IRepositoryEligibilityEvaluator
    {
        public Task EvaluateFullyAndStoreAsync(
            MonitoredRepository repo,
            DateTimeOffset now,
            CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task EvaluateBranchRulesAndStoreAsync(
            MonitoredRepository repo,
            CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }

    /// <summary>Marks every repo eligible — simulates a healthy credential that can reach all repos.</summary>
    private sealed class EligibleEvaluator : IRepositoryEligibilityEvaluator
    {
        public Task EvaluateFullyAndStoreAsync(MonitoredRepository repo, DateTimeOffset now, CancellationToken cancellationToken)
        {
            repo.SetEligibility(new RepositoryEligibility.Eligible());
            return Task.CompletedTask;
        }

        public Task EvaluateBranchRulesAndStoreAsync(MonitoredRepository repo, CancellationToken cancellationToken)
        {
            repo.SetEligibility(new RepositoryEligibility.Eligible());
            return Task.CompletedTask;
        }
    }
}
