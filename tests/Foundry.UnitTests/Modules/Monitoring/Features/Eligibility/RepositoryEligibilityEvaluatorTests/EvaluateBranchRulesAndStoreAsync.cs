using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.CredentialResolution;
using Foundry.Modules.Monitoring.Features.Eligibility;
using Foundry.Modules.Monitoring.Features.PackageSources;
using Foundry.Modules.Monitoring.Features.PackageSources.Probing;
using Foundry.Modules.Monitoring.Features.Providers;
using Foundry.Modules.Monitoring.Features.Providers.Checks;
using Foundry.Modules.Monitoring.Features.Providers.Comments;
using Foundry.Modules.Monitoring.Features.Providers.Feedback;
using Foundry.Modules.Monitoring.Infrastructure;
using Foundry.Modules.Monitoring.Infrastructure.GitHub;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.UnitTests.Fakes.Monitoring;
using Foundry.UnitTests.Modules.Monitoring.Infrastructure;

using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Features.Eligibility.RepositoryEligibilityEvaluatorTests;

public sealed class EvaluateBranchRulesAndStoreAsync
{
    private static MonitoredRepository CreateRepo(
        string slug = "owner/repo",
        WriteProbeVerdict? verdict = null)
    {
        RepositorySlug repositorySlug = RepositorySlug.Create(slug).ValueOrThrow();
        MonitoredRepository repo = MonitoredRepository.Create(repositorySlug, "github.com", pollInterval: null).ValueOrThrow();

        if (verdict is not null)
        {
            repo.SetWriteProbeVerdict(verdict);
        }

        return repo;
    }

    private static RepositoryEligibilityEvaluator CreateSut(
        ICredentialResolver? resolver = null,
        IIssueProviderFactory? providerFactory = null,
        IGitHubWriteProber? writeProber = null,
        IPackageSourceVerdicts? packageSourceVerdicts = null)
    {
        return new RepositoryEligibilityEvaluator(
            resolver ?? new NullCredentialResolver(),
            providerFactory ?? new NullProviderFactory(),
            writeProber ?? new NeverCalledWriteProber(),
            new FakeGitLabTokenGrantReader(),
            packageSourceVerdicts ?? new StubPackageSourceVerdicts(),
            NullLogger<RepositoryEligibilityEvaluator>.Instance);
    }

    [Fact]
    public async Task WhenCredentialTokenIsUnreadable_SetsEligibilityToIneligibleWithCredentialUnreadableViolation()
    {
        // Arrange
        MonitoredRepository repo = CreateRepo(verdict: new WriteProbeVerdict.Granted());
        GitHubCredential credential = GitHubCredential.CreateWithUnreadableToken(
            AccountName.Create("test").ValueOrThrow(),
            BaseUrl.Create("https://github.com").ValueOrThrow());
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(credential),
            providerFactory: new NullProviderFactory());

        // Act
        await sut.EvaluateBranchRulesAndStoreAsync(repo, CancellationToken.None);

        // Assert
        RepositoryEligibility.Ineligible ineligible = repo.Eligibility.ShouldBeOfType<RepositoryEligibility.Ineligible>();
        ineligible.Violations.ShouldHaveSingleItem();
        ineligible.Violations[0].Rule.ShouldBe(EligibilityViolationInfo.CredentialUnreadableRule);
    }

    [Fact]
    public async Task WhenCredentialTokenIsUnreadable_DoesNotInvokeProviderFactory()
    {
        // Arrange
        MonitoredRepository repo = CreateRepo(verdict: new WriteProbeVerdict.Granted());
        GitHubCredential credential = GitHubCredential.CreateWithUnreadableToken(
            AccountName.Create("test").ValueOrThrow(),
            BaseUrl.Create("https://github.com").ValueOrThrow());
        TrackingProviderFactory trackingFactory = new();
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(credential),
            providerFactory: trackingFactory);

        // Act
        await sut.EvaluateBranchRulesAndStoreAsync(repo, CancellationToken.None);

        // Assert
        trackingFactory.WasInvoked.ShouldBeFalse();
    }

    [Fact]
    public async Task WhenCredentialTokenIsInvalid_SetsEligibilityToIneligibleWithCredentialInvalidViolation()
    {
        // Arrange
        MonitoredRepository repo = CreateRepo(verdict: new WriteProbeVerdict.Granted());
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(CreateInvalidCredential()),
            providerFactory: new NullProviderFactory());

        // Act
        await sut.EvaluateBranchRulesAndStoreAsync(repo, CancellationToken.None);

        // Assert
        RepositoryEligibility.Ineligible ineligible = repo.Eligibility.ShouldBeOfType<RepositoryEligibility.Ineligible>();
        ineligible.Violations.ShouldHaveSingleItem();
        ineligible.Violations[0].Rule.ShouldBe(EligibilityViolationInfo.CredentialInvalidRule);
    }

    [Fact]
    public async Task WhenCredentialTokenIsInvalid_DoesNotInvokeProviderFactory()
    {
        // Arrange
        MonitoredRepository repo = CreateRepo(verdict: new WriteProbeVerdict.Granted());
        TrackingProviderFactory trackingFactory = new();
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(CreateInvalidCredential()),
            providerFactory: trackingFactory);

        // Act
        await sut.EvaluateBranchRulesAndStoreAsync(repo, CancellationToken.None);

        // Assert
        trackingFactory.WasInvoked.ShouldBeFalse();
    }

    private static GitHubCredential CreateInvalidCredential()
    {
        GitHubCredential credential = GitHubCredential.Create(
            AccountName.Create("test").ValueOrThrow(),
            new IssuedToken(string.Concat("ghp_", "rejected"), new TokenExpiry.NotChecked()),
            BaseUrl.Create("https://github.com").ValueOrThrow());
        credential.MarkTokenInvalid(new DateTimeOffset(2026, 11, 14, 12, 0, 0, TimeSpan.Zero));
        return credential;
    }
    [Fact]
    public async Task WhenNoCredentialCoversRepo_SetsEligibilityToIneligibleWithNoCredentialViolation()
    {
        // Arrange
        MonitoredRepository repo = CreateRepo("myorg/repo", new WriteProbeVerdict.Granted());
        RepositoryEligibilityEvaluator sut = CreateSut(resolver: new NullCredentialResolver());

        // Act
        await sut.EvaluateBranchRulesAndStoreAsync(repo, CancellationToken.None);

        // Assert
        RepositoryEligibility.Ineligible ineligible = repo.Eligibility.ShouldBeOfType<RepositoryEligibility.Ineligible>();
        ineligible.Violations.ShouldHaveSingleItem();
        ineligible.Violations[0].Rule.ShouldBe("no-credential:myorg");
    }

    [Fact]
    public async Task WhenNoCredentialCoversRepo_DoesNotInvokeProviderFactory()
    {
        // Arrange
        MonitoredRepository repo = CreateRepo(verdict: new WriteProbeVerdict.Granted());
        TrackingProviderFactory trackingFactory = new();
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new NullCredentialResolver(),
            providerFactory: trackingFactory);

        // Act
        await sut.EvaluateBranchRulesAndStoreAsync(repo, CancellationToken.None);

        // Assert
        trackingFactory.WasInvoked.ShouldBeFalse();
    }

    [Fact]
    public async Task WhenVerdictIsDenied_SetsEligibilityToIneligibleWithCannotPushViolation()
    {
        // Arrange
        MonitoredRepository repo = CreateRepo("owner/repo", new WriteProbeVerdict.Denied());
        GitHubCredential credential = GitHubCredential.Create(
            AccountName.Create("test").ValueOrThrow(),
            new IssuedToken("token", new TokenExpiry.NotChecked()),
            BaseUrl.Create("https://github.com").ValueOrThrow());
        TrackingProviderFactory trackingFactory = new();
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(credential),
            providerFactory: trackingFactory);

        // Act
        await sut.EvaluateBranchRulesAndStoreAsync(repo, CancellationToken.None);

        // Assert
        RepositoryEligibility.Ineligible ineligible = repo.Eligibility.ShouldBeOfType<RepositoryEligibility.Ineligible>();
        ineligible.Violations.ShouldHaveSingleItem();
        ineligible.Violations[0].Rule.ShouldBe("cannot-push:owner/repo");
    }

    [Fact]
    public async Task WhenVerdictIsDenied_DoesNotRunBranchRulesGet()
    {
        // Arrange — Denied short-circuits before branch-rules GET
        MonitoredRepository repo = CreateRepo(verdict: new WriteProbeVerdict.Denied());
        GitHubCredential credential = GitHubCredential.Create(
            AccountName.Create("test").ValueOrThrow(),
            new IssuedToken("token", new TokenExpiry.NotChecked()),
            BaseUrl.Create("https://github.com").ValueOrThrow());
        TrackingProviderFactory trackingFactory = new();
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(credential),
            providerFactory: trackingFactory);

        // Act
        await sut.EvaluateBranchRulesAndStoreAsync(repo, CancellationToken.None);

        // Assert
        trackingFactory.WasInvoked.ShouldBeFalse();
    }

    [Fact]
    public async Task WhenVerdictIsUnknown_SetsEligibilityToUnreachable()
    {
        // Arrange — Unknown means never probed; pit-of-success: do not treat as eligible
        MonitoredRepository repo = CreateRepo(verdict: new WriteProbeVerdict.Unknown());
        GitHubCredential credential = GitHubCredential.Create(
            AccountName.Create("test").ValueOrThrow(),
            new IssuedToken("token", new TokenExpiry.NotChecked()),
            BaseUrl.Create("https://github.com").ValueOrThrow());
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(credential),
            providerFactory: new NullProviderFactory());

        // Act
        await sut.EvaluateBranchRulesAndStoreAsync(repo, CancellationToken.None);

        // Assert
        repo.Eligibility.ShouldBeOfType<RepositoryEligibility.Unreachable>();
    }

    [Fact]
    public async Task WhenVerdictIsUnknown_DoesNotRunBranchRulesGet()
    {
        // Arrange — Unknown short-circuits without invoking the provider
        MonitoredRepository repo = CreateRepo(verdict: new WriteProbeVerdict.Unknown());
        GitHubCredential credential = GitHubCredential.Create(
            AccountName.Create("test").ValueOrThrow(),
            new IssuedToken("token", new TokenExpiry.NotChecked()),
            BaseUrl.Create("https://github.com").ValueOrThrow());
        TrackingProviderFactory trackingFactory = new();
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(credential),
            providerFactory: trackingFactory);

        // Act
        await sut.EvaluateBranchRulesAndStoreAsync(repo, CancellationToken.None);

        // Assert
        trackingFactory.WasInvoked.ShouldBeFalse();
    }

    [Fact]
    public async Task WhenVerdictIsGranted_AndBranchProtectionPasses_SetsEligibilityToEligible()
    {
        // Arrange — auto-heal: stored Granted + passing ruleset → Eligible without any probe (ADR 0013)
        MonitoredRepository repo = CreateRepo(verdict: new WriteProbeVerdict.Granted());
        BranchProtection protection = new("main", RejectDirectPushes: true, RejectForcePushes: true, RejectDeletion: true);
        GitHubCredential credential = GitHubCredential.Create(
            AccountName.Create("test").ValueOrThrow(),
            new IssuedToken("token", new TokenExpiry.NotChecked()),
            BaseUrl.Create("https://github.com").ValueOrThrow());
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(credential),
            providerFactory: new StubProviderFactory(Result<BranchProtection>.Ok(protection)));

        // Act
        await sut.EvaluateBranchRulesAndStoreAsync(repo, CancellationToken.None);

        // Assert
        repo.Eligibility.ShouldBeOfType<RepositoryEligibility.Eligible>();
    }

    [Fact]
    public async Task WhenVerdictIsGranted_AndBranchProtectionPasses_DoesNotRunWriteProbe()
    {
        // Arrange — EvaluateBranchRulesAndStoreAsync must not invoke IGitHubWriteProber
        MonitoredRepository repo = CreateRepo(verdict: new WriteProbeVerdict.Granted());
        BranchProtection protection = new("main", RejectDirectPushes: true, RejectForcePushes: true, RejectDeletion: true);
        GitHubCredential credential = GitHubCredential.Create(
            AccountName.Create("test").ValueOrThrow(),
            new IssuedToken("token", new TokenExpiry.NotChecked()),
            BaseUrl.Create("https://github.com").ValueOrThrow());

        // NeverCalledWriteProber throws if invoked — proves no write probe was issued
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(credential),
            providerFactory: new StubProviderFactory(Result<BranchProtection>.Ok(protection)),
            writeProber: new NeverCalledWriteProber());

        // Act
        await sut.EvaluateBranchRulesAndStoreAsync(repo, CancellationToken.None);

        // Assert
        repo.Eligibility.ShouldBeOfType<RepositoryEligibility.Eligible>();
    }

    [Fact]
    public async Task WhenVerdictIsGranted_AndBranchProtectionFails_SetsEligibilityToUnreachable()
    {
        // Arrange
        MonitoredRepository repo = CreateRepo(verdict: new WriteProbeVerdict.Granted());
        GitHubCredential credential = GitHubCredential.Create(
            AccountName.Create("test").ValueOrThrow(),
            new IssuedToken("token", new TokenExpiry.NotChecked()),
            BaseUrl.Create("https://github.com").ValueOrThrow());
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(credential),
            providerFactory: new StubProviderFactory(
                Result<BranchProtection>.Fail(new Error("Provider.Error", "Unreachable"))));

        // Act
        await sut.EvaluateBranchRulesAndStoreAsync(repo, CancellationToken.None);

        // Assert
        repo.Eligibility.ShouldBeOfType<RepositoryEligibility.Unreachable>();
    }

    [Fact]
    public async Task WhenVerdictIsGranted_AndBranchProtectionThrows_SetsEligibilityToUnreachable()
    {
        // Arrange
        MonitoredRepository repo = CreateRepo(verdict: new WriteProbeVerdict.Granted());
        GitHubCredential credential = GitHubCredential.Create(
            AccountName.Create("test").ValueOrThrow(),
            new IssuedToken("token", new TokenExpiry.NotChecked()),
            BaseUrl.Create("https://github.com").ValueOrThrow());
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(credential),
            providerFactory: new ThrowingBranchProtectionProviderFactory());

        // Act
        await sut.EvaluateBranchRulesAndStoreAsync(repo, CancellationToken.None);

        // Assert
        repo.Eligibility.ShouldBeOfType<RepositoryEligibility.Unreachable>();
    }

    [Fact]
    public async Task WhenVerdictIsGranted_AndDirectPushViolation_SetsEligibilityToIneligible()
    {
        // Arrange
        MonitoredRepository repo = CreateRepo(verdict: new WriteProbeVerdict.Granted());
        BranchProtection protection = new("main", RejectDirectPushes: false, RejectForcePushes: true, RejectDeletion: true);
        GitHubCredential credential = GitHubCredential.Create(
            AccountName.Create("test").ValueOrThrow(),
            new IssuedToken("token", new TokenExpiry.NotChecked()),
            BaseUrl.Create("https://github.com").ValueOrThrow());
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(credential),
            providerFactory: new StubProviderFactory(Result<BranchProtection>.Ok(protection)));

        // Act
        await sut.EvaluateBranchRulesAndStoreAsync(repo, CancellationToken.None);

        // Assert
        RepositoryEligibility.Ineligible ineligible = repo.Eligibility.ShouldBeOfType<RepositoryEligibility.Ineligible>();
        ineligible.Violations.ShouldContain(v => v.Rule == EligibilityViolation.AllowDirectPushesRule);
    }

    [Fact]
    public async Task WhenVerdictIsGranted_DoesNotAlterStoredVerdict()
    {
        // Arrange — cheap path must not overwrite the persisted verdict
        MonitoredRepository repo = CreateRepo(verdict: new WriteProbeVerdict.Granted());
        BranchProtection protection = new("main", RejectDirectPushes: true, RejectForcePushes: true, RejectDeletion: true);
        GitHubCredential credential = GitHubCredential.Create(
            AccountName.Create("test").ValueOrThrow(),
            new IssuedToken("token", new TokenExpiry.NotChecked()),
            BaseUrl.Create("https://github.com").ValueOrThrow());
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(credential),
            providerFactory: new StubProviderFactory(Result<BranchProtection>.Ok(protection)));

        // Act
        await sut.EvaluateBranchRulesAndStoreAsync(repo, CancellationToken.None);

        // Assert
        repo.WriteProbeVerdict.ShouldBeOfType<WriteProbeVerdict.Granted>();
    }

    // Returns null — simulates no credential covering the repository
    private const string HostSourceUrl = "https://github.com/api/packages/index.json";
    private const string OtherHostSourceUrl = "https://nuget.pkg.github.com/owner/index.json";

    private static GitHubCredential CreateUsableCredential() =>
        GitHubCredential.Create(AccountName.Create("test").ValueOrThrow(), new IssuedToken("token", new TokenExpiry.NotChecked()), BaseUrl.Create("https://github.com").ValueOrThrow());

    private static MonitoredRepository CreateRepoDeclaring(params string[] sourceUrls)
    {
        MonitoredRepository repo = CreateRepo(verdict: new WriteProbeVerdict.Granted());
        DeclaredPackageSource[] sources = sourceUrls
            .Select((url, index) => DeclaredPackageSource.Create($"source{index}", url).ValueOrThrow())
            .ToArray();
        repo.RecordRootListing(new RootNuGetConfig.Declared("sha", "<configuration />", sources), listingETag: null);
        return repo;
    }

    private static StubProviderFactory PassingBranchRules() =>
        new(Result<BranchProtection>.Ok(
            new BranchProtection("main", RejectDirectPushes: true, RejectForcePushes: true, RejectDeletion: true)));

    [Fact]
    public async Task WhenEveryDeclaredSourceIsReadable_SetsEligibilityToEligible()
    {
        // Arrange
        GitHubCredential credential = CreateUsableCredential();
        MonitoredRepository repo = CreateRepoDeclaring(HostSourceUrl);
        StubPackageSourceVerdicts verdicts = new StubPackageSourceVerdicts()
            .With(HostSourceUrl, new ProbeCredential.Account(credential.Id), new PackageSourceVerdict.Readable());
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(credential),
            providerFactory: PassingBranchRules(),
            packageSourceVerdicts: verdicts);

        // Act
        await sut.EvaluateBranchRulesAndStoreAsync(repo, CancellationToken.None);

        // Assert
        repo.Eligibility.ShouldBeOfType<RepositoryEligibility.Eligible>();
    }

    [Fact]
    public async Task WhenADeclaredSourceIsUnreadable_SetsIneligibleWithAPackageSourceUnreachableViolation()
    {
        // Arrange
        GitHubCredential credential = CreateUsableCredential();
        MonitoredRepository repo = CreateRepoDeclaring(HostSourceUrl);
        StubPackageSourceVerdicts verdicts = new StubPackageSourceVerdicts().With(
            HostSourceUrl,
            new ProbeCredential.Account(credential.Id),
            new PackageSourceVerdict.Unreadable(401, "service index returned 401"));
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(credential),
            providerFactory: PassingBranchRules(),
            packageSourceVerdicts: verdicts);

        // Act
        await sut.EvaluateBranchRulesAndStoreAsync(repo, CancellationToken.None);

        // Assert
        RepositoryEligibility.Ineligible ineligible = repo.Eligibility.ShouldBeOfType<RepositoryEligibility.Ineligible>();
        ineligible.Violations.ShouldHaveSingleItem().Rule.ShouldBe("package-source-unreadable:" + HostSourceUrl);
    }

    [Fact]
    public async Task WhenADeclaredSourceIsUnchecked_SetsIneligibleWithAPackageSourceUnreachableViolation()
    {
        // Arrange
        MonitoredRepository repo = CreateRepoDeclaring(HostSourceUrl);
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(CreateUsableCredential()),
            providerFactory: PassingBranchRules(),
            packageSourceVerdicts: new StubPackageSourceVerdicts());

        // Act
        await sut.EvaluateBranchRulesAndStoreAsync(repo, CancellationToken.None);

        // Assert
        RepositoryEligibility.Ineligible ineligible = repo.Eligibility.ShouldBeOfType<RepositoryEligibility.Ineligible>();
        ineligible.Violations.ShouldHaveSingleItem().Rule.ShouldBe("package-source-unreadable:" + HostSourceUrl);
    }

    [Fact]
    public async Task WhenTheSourceIsReadableOnlyWithAnotherCredential_SetsIneligible()
    {
        // Arrange
        GitHubCredential credential = CreateUsableCredential();
        MonitoredRepository repo = CreateRepoDeclaring(HostSourceUrl);
        StubPackageSourceVerdicts verdicts = new StubPackageSourceVerdicts()
            .With(HostSourceUrl, new ProbeCredential.Account(CredentialId.New()), new PackageSourceVerdict.Readable());
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(credential),
            providerFactory: PassingBranchRules(),
            packageSourceVerdicts: verdicts);

        // Act
        await sut.EvaluateBranchRulesAndStoreAsync(repo, CancellationToken.None);

        // Assert
        repo.Eligibility.ShouldBeOfType<RepositoryEligibility.Ineligible>();
    }

    [Fact]
    public async Task WhenTheSourceIsOnAnotherHost_JudgesItByItsAnonymousVerdict()
    {
        // Arrange
        MonitoredRepository repo = CreateRepoDeclaring(OtherHostSourceUrl);
        StubPackageSourceVerdicts verdicts = new StubPackageSourceVerdicts()
            .With(OtherHostSourceUrl, new ProbeCredential.Anonymous(), new PackageSourceVerdict.Readable());
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(CreateUsableCredential()),
            providerFactory: PassingBranchRules(),
            packageSourceVerdicts: verdicts);

        // Act
        await sut.EvaluateBranchRulesAndStoreAsync(repo, CancellationToken.None);

        // Assert
        repo.Eligibility.ShouldBeOfType<RepositoryEligibility.Eligible>();
        verdicts.Reads.ShouldHaveSingleItem().Credential.ShouldBeOfType<ProbeCredential.Anonymous>();
    }

    [Fact]
    public async Task WhenBranchRulesAlsoFail_JoinsBothInOneIneligibleList()
    {
        // Arrange
        MonitoredRepository repo = CreateRepoDeclaring(HostSourceUrl);
        BranchProtection protection = new("main", RejectDirectPushes: false, RejectForcePushes: true, RejectDeletion: true);
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(CreateUsableCredential()),
            providerFactory: new StubProviderFactory(Result<BranchProtection>.Ok(protection)),
            packageSourceVerdicts: new StubPackageSourceVerdicts());

        // Act
        await sut.EvaluateBranchRulesAndStoreAsync(repo, CancellationToken.None);

        // Assert
        RepositoryEligibility.Ineligible ineligible = repo.Eligibility.ShouldBeOfType<RepositoryEligibility.Ineligible>();
        ineligible.Violations.Select(v => v.Rule).ShouldBe(
            [EligibilityViolation.AllowDirectPushesRule, "package-source-unreadable:" + HostSourceUrl]);
    }

    [Fact]
    public async Task WhenBranchRulesAreUnavailable_AnUnreadableSourceMakesItIneligible()
    {
        // Arrange
        MonitoredRepository repo = CreateRepoDeclaring(HostSourceUrl);
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(CreateUsableCredential()),
            providerFactory: new StubProviderFactory(Result<BranchProtection>.Fail(new Error("Provider.Error", "Unreachable"))),
            packageSourceVerdicts: new StubPackageSourceVerdicts());

        // Act
        await sut.EvaluateBranchRulesAndStoreAsync(repo, CancellationToken.None);

        // Assert
        RepositoryEligibility.Ineligible ineligible = repo.Eligibility.ShouldBeOfType<RepositoryEligibility.Ineligible>();
        ineligible.Violations.ShouldHaveSingleItem().Rule.ShouldBe("package-source-unreadable:" + HostSourceUrl);
    }

    [Fact]
    public async Task WhenTheRootConfigIsInvalid_SetsIneligibleWithANuGetConfigInvalidViolation()
    {
        // Arrange
        MonitoredRepository repo = CreateRepo(verdict: new WriteProbeVerdict.Granted());
        repo.RecordRootListing(new RootNuGetConfig.Invalid("sha", "<configuration", "unexpected end of file"), listingETag: null);
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(CreateUsableCredential()),
            providerFactory: PassingBranchRules());

        // Act
        await sut.EvaluateBranchRulesAndStoreAsync(repo, CancellationToken.None);

        // Assert
        RepositoryEligibility.Ineligible ineligible = repo.Eligibility.ShouldBeOfType<RepositoryEligibility.Ineligible>();
        ineligible.Violations.ShouldHaveSingleItem().Rule.ShouldBe("nuget-config-invalid");
    }

    [Fact]
    public async Task WhenNoCredentialCoversRepo_ReportsOnlyNoCredential()
    {
        // Arrange
        MonitoredRepository repo = CreateRepoDeclaring(HostSourceUrl);
        RepositoryEligibilityEvaluator sut = CreateSut(packageSourceVerdicts: new StubPackageSourceVerdicts());

        // Act
        await sut.EvaluateBranchRulesAndStoreAsync(repo, CancellationToken.None);

        // Assert
        RepositoryEligibility.Ineligible ineligible = repo.Eligibility.ShouldBeOfType<RepositoryEligibility.Ineligible>();
        ineligible.Violations.ShouldHaveSingleItem().Rule.ShouldStartWith(EligibilityViolationInfo.NoCredentialRulePrefix);
    }

    private static GitHubCredential CreateTokenCredential() =>
        GitHubCredential.Create(
            AccountName.Create("test").ValueOrThrow(),
            new IssuedToken("token", new TokenExpiry.NotChecked()),
            BaseUrl.Create("https://github.com").ValueOrThrow());

    private static async Task<MonitoredRepository> PlanLimitedRepoAsync()
    {
        MonitoredRepository repo = CreateRepo(verdict: new WriteProbeVerdict.Granted());
        await CreateSut(
                resolver: new StubCredentialResolver(CreateTokenCredential()),
                providerFactory: new StubProviderFactory(Result<BranchProtection>.Ok(BranchProtection.UnavailableOnPlan("main"))))
            .EvaluateBranchRulesAndStoreAsync(repo, CancellationToken.None);
        return repo;
    }

    [Fact]
    public async Task WhenThePlanOffersNoBranchRules_SetsEligibleAndRecordsThePlanLimit()
    {
        // Arrange / Act
        MonitoredRepository repo = await PlanLimitedRepoAsync();

        // Assert
        repo.ShouldSatisfyAllConditions(
            () => repo.Eligibility.ShouldBeOfType<RepositoryEligibility.Eligible>()
                .BranchRulesUnavailableOnPlan.ShouldBeTrue(),
            () => repo.BranchRulesUnavailableOnPlan.ShouldBeTrue());
    }

    [Fact]
    public async Task WhenAPlanLimitedRepositoryLaterOffersBranchRules_ClearsThePlanLimit()
    {
        // Arrange
        MonitoredRepository repo = await PlanLimitedRepoAsync();
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(CreateTokenCredential()),
            providerFactory: new StubProviderFactory(Result<BranchProtection>.Ok(new BranchProtection("main", false, false, false))));

        // Act
        await sut.EvaluateBranchRulesAndStoreAsync(repo, CancellationToken.None);

        // Assert
        repo.ShouldSatisfyAllConditions(
            () => repo.Eligibility.ShouldBeOfType<RepositoryEligibility.Ineligible>(),
            () => repo.BranchRulesUnavailableOnPlan.ShouldBeFalse());
    }

    [Fact]
    public async Task WhenAnOptedInPlanLimitedRepositoryLaterOffersBranchRulesWithoutThem_OwesTheBranchRulesWrite()
    {
        // Arrange
        MonitoredRepository repo = await PlanLimitedRepoAsync();
        repo.OptInToBranchRules();
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(CreateTokenCredential()),
            providerFactory: new StubProviderFactory(Result<BranchProtection>.Ok(new BranchProtection("main", false, false, false))));

        // Act
        await sut.EvaluateBranchRulesAndStoreAsync(repo, CancellationToken.None);

        // Assert
        repo.BranchRulesWriteOwed.ShouldBeTrue();
    }

    [Fact]
    public async Task WhenAnOptedInPlanLimitedRepositoryLaterOffersBranchRulesAndHasThem_OwesNothing()
    {
        // Arrange
        MonitoredRepository repo = await PlanLimitedRepoAsync();
        repo.OptInToBranchRules();
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(CreateTokenCredential()),
            providerFactory: new StubProviderFactory(Result<BranchProtection>.Ok(new BranchProtection("main", true, true, true))));

        // Act
        await sut.EvaluateBranchRulesAndStoreAsync(repo, CancellationToken.None);

        // Assert
        repo.BranchRulesWriteOwed.ShouldBeFalse();
    }

    [Fact]
    public async Task WhenTheBranchRulesReadFailsOnAPlanLimitedRepository_KeepsThePlanLimit()
    {
        // Arrange
        MonitoredRepository repo = await PlanLimitedRepoAsync();
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(CreateTokenCredential()),
            providerFactory: new StubProviderFactory(Result<BranchProtection>.Fail(GitHubErrors.RateLimitExhausted)));

        // Act
        await sut.EvaluateBranchRulesAndStoreAsync(repo, CancellationToken.None);

        // Assert
        repo.ShouldSatisfyAllConditions(
            () => repo.Eligibility.ShouldBeOfType<RepositoryEligibility.Unreachable>(),
            () => repo.BranchRulesUnavailableOnPlan.ShouldBeTrue());
    }

    [Fact]
    public async Task WhenTheVerdictIsDeniedOnAPlanLimitedRepository_KeepsThePlanLimit()
    {
        // Arrange
        MonitoredRepository repo = await PlanLimitedRepoAsync();
        repo.SetWriteProbeVerdict(new WriteProbeVerdict.Denied(ProbedAt: DateTimeOffset.UnixEpoch));
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(CreateTokenCredential()),
            providerFactory: new StubProviderFactory(Result<BranchProtection>.Ok(new BranchProtection("main", false, false, false))));

        // Act
        await sut.EvaluateBranchRulesAndStoreAsync(repo, CancellationToken.None);

        // Assert
        repo.BranchRulesUnavailableOnPlan.ShouldBeTrue();
    }

    [Fact]
    public async Task WhenThePlanOffersNoBranchRulesAndASourceIsUnreadable_KeepsThePlanLimitBesideTheIneligibility()
    {
        // Arrange
        MonitoredRepository repo = CreateRepo(verdict: new WriteProbeVerdict.Granted());
        repo.RecordRootListing(new RootNuGetConfig.Invalid("sha", "<configuration", "unexpected end of file"), listingETag: null);
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(CreateTokenCredential()),
            providerFactory: new StubProviderFactory(Result<BranchProtection>.Ok(BranchProtection.UnavailableOnPlan("main"))));

        // Act
        await sut.EvaluateBranchRulesAndStoreAsync(repo, CancellationToken.None);

        // Assert
        repo.ShouldSatisfyAllConditions(
            () => repo.Eligibility.ShouldBeOfType<RepositoryEligibility.Ineligible>(),
            () => repo.BranchRulesUnavailableOnPlan.ShouldBeTrue());
    }

    private sealed class NullCredentialResolver : ICredentialResolver
    {
        public Task<Credential?> ResolveAsync(
            string host,
            RepositorySlug slug,
            CancellationToken cancellationToken)
            => Task.FromResult<Credential?>(null);
    }

    private sealed class StubCredentialResolver(Credential credential) : ICredentialResolver
    {
        public Task<Credential?> ResolveAsync(
            string host,
            RepositorySlug slug,
            CancellationToken cancellationToken)
            => Task.FromResult<Credential?>(credential);
    }

    private sealed class NullProviderFactory : IIssueProviderFactory
    {
        public IIssueProvider CreateProvider(Credential credential, string token) =>
            throw new InvalidOperationException("Provider factory must not be called when verdict short-circuits.");
    }

    private sealed class TrackingProviderFactory : IIssueProviderFactory
    {
        public bool WasInvoked { get; private set; }

        public IIssueProvider CreateProvider(Credential credential, string token)
        {
            WasInvoked = true;
            return new NullProvider();
        }

        private sealed class NullProvider : IIssueProvider
        {
            public Task<Result<BranchProtection>> GetBranchProtectionAsync(
                RepositorySlug slug,
                CancellationToken cancellationToken)
                => Task.FromResult(Result<BranchProtection>.Ok(
                    new BranchProtection("main", true, true, true)));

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
                => Task.FromResult(Result<bool>.Ok(false));

            public Task<Result<ReviewFeedback>> GetReviewFeedbackAsync(
                RepositorySlug slug,
                string pullRequestUrl,
                DateTimeOffset since,
                PostedCommentIds postedComments,
                CancellationToken cancellationToken)
                => Task.FromResult(Result<ReviewFeedback>.Ok(new ReviewFeedback([], OmittedCommentCount: 0, NewestCommentAt: null)));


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
                => Task.FromResult(
                    Result<MergeRequestByBranch>.Ok(new MergeRequestByBranch(MergeRequestPresence.None, null)));

            public Task<Result<BranchCommitSummary>> GetBranchCommitSummaryAsync(
                RepositorySlug slug,
                string branchName,
                CancellationToken cancellationToken)
                => Task.FromResult(
                    Result<BranchCommitSummary>.Fail(new Error("Provider.NoCommit", "No commit found")));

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

    private sealed class StubProviderFactory(
        Result<BranchProtection> branchProtectionResult,
        Result<bool>? canPushResult = null) : IIssueProviderFactory
    {
        private readonly Result<bool> _canPushResult = canPushResult ?? Result<bool>.Ok(true);

        public IIssueProvider CreateProvider(Credential credential, string token) =>
            new StubProvider(branchProtectionResult, _canPushResult);
    }

    private sealed class ThrowingBranchProtectionProviderFactory : IIssueProviderFactory
    {
        public IIssueProvider CreateProvider(Credential credential, string token) =>
            new ThrowingBranchProtectionProvider();
    }

    private sealed class StubProvider(
        Result<BranchProtection> branchProtectionResult,
        Result<bool>? canPushResult = null) : IIssueProvider
    {
        private readonly Result<bool> _canPushResult = canPushResult ?? Result<bool>.Ok(true);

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
            => Task.FromResult(Result<bool>.Ok(false));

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
            => Task.FromResult(branchProtectionResult);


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
            => Task.FromResult(
                Result<MergeRequestByBranch>.Ok(new MergeRequestByBranch(MergeRequestPresence.None, null)));

        public Task<Result<BranchCommitSummary>> GetBranchCommitSummaryAsync(
            RepositorySlug slug,
            string branchName,
            CancellationToken cancellationToken)
            => Task.FromResult(
                Result<BranchCommitSummary>.Fail(new Error("Provider.NoCommit", "No commit found")));

        public Task<Result<bool>> CanPushAsync(
            RepositorySlug slug,
            CancellationToken cancellationToken)
            => Task.FromResult(_canPushResult);

        public Task<Result<Checks>> GetChecksAsync(
            RepositorySlug slug,
            string pullRequestUrl,
            CancellationToken cancellationToken)
            => Task.FromResult(Result<Checks>.Ok(new Checks.NoneDetected()));
    }

    private sealed class ThrowingBranchProtectionProvider : IIssueProvider
    {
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
            => Task.FromResult(Result<bool>.Ok(false));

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
            => throw new HttpRequestException("Connection refused");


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
            => Task.FromResult(
                Result<MergeRequestByBranch>.Ok(new MergeRequestByBranch(MergeRequestPresence.None, null)));

        public Task<Result<BranchCommitSummary>> GetBranchCommitSummaryAsync(
            RepositorySlug slug,
            string branchName,
            CancellationToken cancellationToken)
            => Task.FromResult(
                Result<BranchCommitSummary>.Fail(new Error("Provider.NoCommit", "No commit found")));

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

    // Throws if invoked — proves no write probe was issued during the cheap evaluation path
    private sealed class NeverCalledWriteProber : IGitHubWriteProber
    {
        public Task<Result<WritePermissionProbeResult>> ProbeWriteAccessAsync(
            Uri apiBaseUrl,
            RepositorySlug slug,
            string token,
            CancellationToken cancellationToken)
            => throw new InvalidOperationException(
                "EvaluateBranchRulesAndStoreAsync must not invoke the write prober.");
    }
}
