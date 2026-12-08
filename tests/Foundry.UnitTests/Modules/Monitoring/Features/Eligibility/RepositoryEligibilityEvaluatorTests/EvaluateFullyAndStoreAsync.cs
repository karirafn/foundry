using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Accounts;
using Foundry.Modules.Monitoring.Features.Accounts.Tokens;
using Foundry.Modules.Monitoring.Features.CredentialResolution;
using Foundry.Modules.Monitoring.Features.Eligibility;
using Foundry.Modules.Monitoring.Features.Providers;
using Foundry.Modules.Monitoring.Features.Providers.Checks;
using Foundry.Modules.Monitoring.Features.Providers.Comments;
using Foundry.Modules.Monitoring.Features.Providers.Feedback;
using Foundry.Modules.Monitoring.Infrastructure;
using Foundry.Modules.Monitoring.Infrastructure.GitHub;
using Foundry.Modules.Monitoring.Infrastructure.GitLab;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.UnitTests.Fakes.Monitoring;
using Foundry.UnitTests.Modules.Monitoring.Infrastructure;

using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Features.Eligibility.RepositoryEligibilityEvaluatorTests;

public sealed class EvaluateFullyAndStoreAsync
{
    private static MonitoredRepository CreateRepo(string slug = "owner/repo")
    {
        RepositorySlug repositorySlug = RepositorySlug.Create(slug).ValueOrThrow();
        return MonitoredRepository.Create(repositorySlug, "github.com", pollInterval: null).ValueOrThrow();
    }

    private static RepositoryEligibilityEvaluator CreateSut(
        ICredentialResolver? resolver = null,
        IIssueProviderFactory? providerFactory = null,
        IGitHubWriteProber? writeProber = null,
        IGitLabTokenGrantReader? gitLabGrantReader = null)
    {
        return new RepositoryEligibilityEvaluator(
            resolver ?? new NullCredentialResolver(),
            providerFactory ?? new NullProviderFactory(),
            writeProber ?? new GrantedWriteProber(),
            gitLabGrantReader ?? new FakeGitLabTokenGrantReader(),
            new StubPackageSourceVerdicts(),
            NullLogger<RepositoryEligibilityEvaluator>.Instance);
    }

    private static readonly DateTimeOffset Now = new(2026, 8, 25, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task WhenCredentialTokenIsUnreadable_SetsEligibilityToIneligibleWithCredentialUnreadableViolation()
    {
        // Arrange
        MonitoredRepository repo = CreateRepo();
        GitHubCredential credential = GitHubCredential.CreateWithUnreadableToken(
            AccountName.Create("test").ValueOrThrow(),
            BaseUrl.Create("https://github.com").ValueOrThrow());
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(credential),
            providerFactory: new NullProviderFactory());

        // Act
        await sut.EvaluateFullyAndStoreAsync(repo, Now, CancellationToken.None);

        // Assert
        RepositoryEligibility.Ineligible ineligible = repo.Eligibility.ShouldBeOfType<RepositoryEligibility.Ineligible>();
        ineligible.Violations.ShouldHaveSingleItem();
        ineligible.Violations[0].Rule.ShouldBe(EligibilityViolationInfo.CredentialUnreadableRule);
    }

    [Fact]
    public async Task WhenCredentialTokenIsUnreadable_DoesNotInvokeProviderFactory()
    {
        // Arrange
        MonitoredRepository repo = CreateRepo();
        GitHubCredential credential = GitHubCredential.CreateWithUnreadableToken(
            AccountName.Create("test").ValueOrThrow(),
            BaseUrl.Create("https://github.com").ValueOrThrow());
        TrackingProviderFactory trackingFactory = new();
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(credential),
            providerFactory: trackingFactory);

        // Act
        await sut.EvaluateFullyAndStoreAsync(repo, Now, CancellationToken.None);

        // Assert
        trackingFactory.WasInvoked.ShouldBeFalse();
    }

    [Fact]
    public async Task WhenCredentialTokenIsInvalid_SetsEligibilityToIneligibleWithCredentialInvalidViolation()
    {
        // Arrange
        MonitoredRepository repo = CreateRepo();
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(CreateInvalidCredential()),
            providerFactory: new NullProviderFactory());

        // Act
        await sut.EvaluateFullyAndStoreAsync(repo, Now, CancellationToken.None);

        // Assert
        RepositoryEligibility.Ineligible ineligible = repo.Eligibility.ShouldBeOfType<RepositoryEligibility.Ineligible>();
        ineligible.Violations.ShouldHaveSingleItem();
        ineligible.Violations[0].Rule.ShouldBe(EligibilityViolationInfo.CredentialInvalidRule);
    }

    [Fact]
    public async Task WhenCredentialTokenIsInvalid_DoesNotInvokeProviderFactory()
    {
        // Arrange
        MonitoredRepository repo = CreateRepo();
        TrackingProviderFactory trackingFactory = new();
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(CreateInvalidCredential()),
            providerFactory: trackingFactory);

        // Act
        await sut.EvaluateFullyAndStoreAsync(repo, Now, CancellationToken.None);

        // Assert
        trackingFactory.WasInvoked.ShouldBeFalse();
    }

    private static GitHubCredential CreateInvalidCredential()
    {
        GitHubCredential credential = GitHubCredential.Create(
            AccountName.Create("test").ValueOrThrow(),
            new IssuedToken(string.Concat("ghp_", "rejected"), new TokenExpiry.NotChecked()),
            BaseUrl.Create("https://github.com").ValueOrThrow());
        credential.MarkTokenInvalid(Now);
        return credential;
    }
    [Fact]
    public async Task WhenNoCredentialCoversRepo_SetsEligibilityToIneligibleWithNoCredentialViolation()
    {
        // Arrange
        MonitoredRepository repo = CreateRepo("myorg/repo");
        RepositoryEligibilityEvaluator sut = CreateSut(resolver: new NullCredentialResolver());

        // Act
        await sut.EvaluateFullyAndStoreAsync(repo, Now, CancellationToken.None);

        // Assert
        RepositoryEligibility.Ineligible ineligible = repo.Eligibility.ShouldBeOfType<RepositoryEligibility.Ineligible>();
        ineligible.Violations.ShouldHaveSingleItem();
        ineligible.Violations[0].Rule.ShouldBe("no-credential:myorg");
    }

    [Fact]
    public async Task WhenNoCredentialCoversRepo_DoesNotInvokeProviderFactory()
    {
        // Arrange
        MonitoredRepository repo = CreateRepo("myorg/repo");
        TrackingProviderFactory trackingFactory = new();
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new NullCredentialResolver(),
            providerFactory: trackingFactory);

        // Act
        await sut.EvaluateFullyAndStoreAsync(repo, Now, CancellationToken.None);

        // Assert
        trackingFactory.WasInvoked.ShouldBeFalse();
    }

    [Fact]
    public async Task WhenNoCredentialCoversRepo_ReportsTopLevelNamespace()
    {
        // Arrange — "a/b/c/repo" has top-level namespace "a" (last in PrefixesOf, which is longest-first)
        MonitoredRepository repo = CreateRepo("a/b/c/repo");
        RepositoryEligibilityEvaluator sut = CreateSut(resolver: new NullCredentialResolver());

        // Act
        await sut.EvaluateFullyAndStoreAsync(repo, Now, CancellationToken.None);

        // Assert
        RepositoryEligibility.Ineligible ineligible = repo.Eligibility.ShouldBeOfType<RepositoryEligibility.Ineligible>();
        ineligible.Violations[0].Rule.ShouldBe("no-credential:a");
    }

    [Fact]
    public async Task WhenGitHubCredentialCoversRepo_AndProbeGranted_AndBranchProtectionPasses_SetsEligibilityToEligible()
    {
        // Arrange
        MonitoredRepository repo = CreateRepo();
        BranchProtection protection = new("main", RejectDirectPushes: true, RejectForcePushes: true, RejectDeletion: true);
        GitHubCredential credential = GitHubCredential.Create(
            AccountName.Create("test").ValueOrThrow(),
            new IssuedToken(FineGrainedToken, new TokenExpiry.NotChecked()),
            BaseUrl.Create("https://github.com").ValueOrThrow());
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(credential),
            providerFactory: new StubProviderFactory(Result<BranchProtection>.Ok(protection)),
            writeProber: new GrantedWriteProber());

        // Act
        await sut.EvaluateFullyAndStoreAsync(repo, Now, CancellationToken.None);

        // Assert
        repo.Eligibility.ShouldBeOfType<RepositoryEligibility.Eligible>();
        repo.WriteProbeVerdict.ShouldBeOfType<WriteProbeVerdict.Granted>();
    }

    [Fact]
    public async Task WhenGitHubProbeReturnsMissing_SetsEligibilityToIneligibleWithCannotPushViolation()
    {
        // Arrange
        MonitoredRepository repo = CreateRepo("owner/repo");
        GitHubCredential credential = GitHubCredential.Create(
            AccountName.Create("test").ValueOrThrow(),
            new IssuedToken(FineGrainedToken, new TokenExpiry.NotChecked()),
            BaseUrl.Create("https://github.com").ValueOrThrow());
        BranchProtection protection = new("main", RejectDirectPushes: true, RejectForcePushes: true, RejectDeletion: true);
        StubProviderFactory factory = new(Result<BranchProtection>.Ok(protection));
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(credential),
            providerFactory: factory,
            writeProber: new MissingWriteProber(WritePermission.Contents));

        // Act
        await sut.EvaluateFullyAndStoreAsync(repo, Now, CancellationToken.None);

        // Assert
        RepositoryEligibility.Ineligible ineligible = repo.Eligibility.ShouldBeOfType<RepositoryEligibility.Ineligible>();
        ineligible.Violations.ShouldHaveSingleItem();
        ineligible.Violations[0].Rule.ShouldBe("cannot-push:owner/repo");
        factory.CreatedProvider.ShouldBeNull();
        repo.WriteProbeVerdict.ShouldBeOfType<WriteProbeVerdict.Denied>();
    }

    [Fact]
    public async Task WhenGitHubProbeReturnsMissing_StampsDeniedWithEvaluationTime()
    {
        // Arrange
        MonitoredRepository repo = CreateRepo("owner/repo");
        GitHubCredential credential = GitHubCredential.Create(
            AccountName.Create("test").ValueOrThrow(),
            new IssuedToken(FineGrainedToken, new TokenExpiry.NotChecked()),
            BaseUrl.Create("https://github.com").ValueOrThrow());
        BranchProtection protection = new("main", RejectDirectPushes: true, RejectForcePushes: true, RejectDeletion: true);
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(credential),
            providerFactory: new StubProviderFactory(Result<BranchProtection>.Ok(protection)),
            writeProber: new MissingWriteProber(WritePermission.Contents));

        // Act
        await sut.EvaluateFullyAndStoreAsync(repo, Now, CancellationToken.None);

        // Assert
        repo.WriteProbeVerdict.ShouldBeOfType<WriteProbeVerdict.Denied>().ProbedAt.ShouldBe(Now);
    }

    [Fact]
    public async Task WhenGitHubProbeReturnsTransportFailure_SetsEligibilityToUnreachable()
    {
        // Arrange
        MonitoredRepository repo = CreateRepo();
        GitHubCredential credential = GitHubCredential.Create(
            AccountName.Create("test").ValueOrThrow(),
            new IssuedToken(FineGrainedToken, new TokenExpiry.NotChecked()),
            BaseUrl.Create("https://github.com").ValueOrThrow());
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(credential),
            providerFactory: new NullProviderFactory(),
            writeProber: new FailingWriteProber());

        // Act
        await sut.EvaluateFullyAndStoreAsync(repo, Now, CancellationToken.None);

        // Assert
        repo.Eligibility.ShouldBeOfType<RepositoryEligibility.Unreachable>();
    }

    [Fact]
    public async Task WhenGitHubProbeReturnsTransportFailure_SetsWriteProbeVerdictToUnknownTransport()
    {
        // Arrange
        MonitoredRepository repo = CreateRepo();
        GitHubCredential credential = GitHubCredential.Create(
            AccountName.Create("test").ValueOrThrow(),
            new IssuedToken(FineGrainedToken, new TokenExpiry.NotChecked()),
            BaseUrl.Create("https://github.com").ValueOrThrow());
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(credential),
            providerFactory: new NullProviderFactory(),
            writeProber: new FailingWriteProber());

        // Act
        await sut.EvaluateFullyAndStoreAsync(repo, Now, CancellationToken.None);

        // Assert
        WriteProbeVerdict.Unknown unknown = repo.WriteProbeVerdict.ShouldBeOfType<WriteProbeVerdict.Unknown>();
        unknown.LastAttemptedAt.ShouldBe(Now);
        unknown.Reason.ShouldBe(UnknownReason.Transport);
    }

    [Fact]
    public async Task WhenGitHubProbeReturnsRateLimitFailure_SetsEligibilityToUnreachable()
    {
        // Arrange — AC #4: rate-limit failure must not produce Ineligible with cannot-push violation.
        MonitoredRepository repo = CreateRepo();
        GitHubCredential credential = GitHubCredential.Create(
            AccountName.Create("test").ValueOrThrow(),
            new IssuedToken(FineGrainedToken, new TokenExpiry.NotChecked()),
            BaseUrl.Create("https://github.com").ValueOrThrow());
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(credential),
            providerFactory: new NullProviderFactory(),
            writeProber: new RateLimitedWriteProber());

        // Act
        await sut.EvaluateFullyAndStoreAsync(repo, Now, CancellationToken.None);

        // Assert
        repo.Eligibility.ShouldBeOfType<RepositoryEligibility.Unreachable>();
    }

    [Fact]
    public async Task WhenGitHubProbeReturnsRateLimitFailure_SetsWriteProbeVerdictToUnknownRateLimited()
    {
        // Arrange — AC #5: verdict stamps LastAttemptedAt so the self-heal cooldown applies.
        MonitoredRepository repo = CreateRepo();
        GitHubCredential credential = GitHubCredential.Create(
            AccountName.Create("test").ValueOrThrow(),
            new IssuedToken(FineGrainedToken, new TokenExpiry.NotChecked()),
            BaseUrl.Create("https://github.com").ValueOrThrow());
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(credential),
            providerFactory: new NullProviderFactory(),
            writeProber: new RateLimitedWriteProber());

        // Act
        await sut.EvaluateFullyAndStoreAsync(repo, Now, CancellationToken.None);

        // Assert
        WriteProbeVerdict.Unknown unknown = repo.WriteProbeVerdict.ShouldBeOfType<WriteProbeVerdict.Unknown>();
        unknown.LastAttemptedAt.ShouldBe(Now);
        unknown.Reason.ShouldBe(UnknownReason.RateLimited);
    }

    [Fact]
    public async Task WhenWriteProberThrows_AndPreviousVerdictWasGranted_SetsWriteProbeVerdictToUnknown()
    {
        // Arrange — repo starts with a persisted Granted verdict from a previous cycle
        MonitoredRepository repo = CreateRepo();
        repo.SetWriteProbeVerdict(new WriteProbeVerdict.Granted());
        GitHubCredential credential = GitHubCredential.Create(
            AccountName.Create("test").ValueOrThrow(),
            new IssuedToken(FineGrainedToken, new TokenExpiry.NotChecked()),
            BaseUrl.Create("https://github.com").ValueOrThrow());
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(credential),
            providerFactory: new NullProviderFactory(),
            writeProber: new ThrowingWriteProber());

        // Act
        await sut.EvaluateFullyAndStoreAsync(repo, Now, CancellationToken.None);

        // Assert
        WriteProbeVerdict.Unknown unknown = repo.WriteProbeVerdict.ShouldBeOfType<WriteProbeVerdict.Unknown>();
        unknown.LastAttemptedAt.ShouldBe(Now);
    }

    [Fact]
    public async Task WhenWriteProberThrows_AndPreviousVerdictWasGranted_SetsEligibilityToUnreachable()
    {
        // Arrange — repo starts with a persisted Granted verdict from a previous cycle
        MonitoredRepository repo = CreateRepo();
        repo.SetWriteProbeVerdict(new WriteProbeVerdict.Granted());
        GitHubCredential credential = GitHubCredential.Create(
            AccountName.Create("test").ValueOrThrow(),
            new IssuedToken(FineGrainedToken, new TokenExpiry.NotChecked()),
            BaseUrl.Create("https://github.com").ValueOrThrow());
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(credential),
            providerFactory: new NullProviderFactory(),
            writeProber: new ThrowingWriteProber());

        // Act
        await sut.EvaluateFullyAndStoreAsync(repo, Now, CancellationToken.None);

        // Assert
        repo.Eligibility.ShouldBeOfType<RepositoryEligibility.Unreachable>();
    }

    [Fact]
    public async Task WhenGitLabCredentialCoversRepo_AndCanPushReturnsFalse_SetsEligibilityToIneligibleWithCannotPushViolation()
    {
        // Arrange
        MonitoredRepository repo = CreateRepo("owner/repo");
        GitLabCredential credential = GitLabCredential.Create(
            AccountName.Create("test").ValueOrThrow(),
            new IssuedToken(FineGrainedToken, new TokenExpiry.NotChecked()),
            BaseUrl.Create("https://gitlab.com").ValueOrThrow());
        BranchProtection protection = new("main", RejectDirectPushes: true, RejectForcePushes: true, RejectDeletion: true);
        StubProviderFactory factory = new(
            Result<BranchProtection>.Ok(protection),
            canPushResult: Result<bool>.Ok(false));
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(credential),
            providerFactory: factory,
            writeProber: new GrantedWriteProber());

        // Act
        await sut.EvaluateFullyAndStoreAsync(repo, Now, CancellationToken.None);

        // Assert
        RepositoryEligibility.Ineligible ineligible = repo.Eligibility.ShouldBeOfType<RepositoryEligibility.Ineligible>();
        ineligible.Violations.ShouldHaveSingleItem();
        ineligible.Violations[0].Rule.ShouldBe("cannot-push:owner/repo");
        factory.CreatedProvider.ShouldNotBeNull();
        factory.CreatedProvider!.BranchProtectionWasCalled.ShouldBeFalse();
        repo.WriteProbeVerdict.ShouldBeOfType<WriteProbeVerdict.Denied>();
    }

    [Fact]
    public async Task WhenGitLabCredentialCoversRepo_AndCanPushReturnsFalse_StampsDeniedWithEvaluationTime()
    {
        // Arrange
        MonitoredRepository repo = CreateRepo("owner/repo");
        GitLabCredential credential = GitLabCredential.Create(
            AccountName.Create("test").ValueOrThrow(),
            new IssuedToken(FineGrainedToken, new TokenExpiry.NotChecked()),
            BaseUrl.Create("https://gitlab.com").ValueOrThrow());
        BranchProtection protection = new("main", RejectDirectPushes: true, RejectForcePushes: true, RejectDeletion: true);
        StubProviderFactory factory = new(
            Result<BranchProtection>.Ok(protection),
            canPushResult: Result<bool>.Ok(false));
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(credential),
            providerFactory: factory);

        // Act
        await sut.EvaluateFullyAndStoreAsync(repo, Now, CancellationToken.None);

        // Assert
        repo.WriteProbeVerdict.ShouldBeOfType<WriteProbeVerdict.Denied>().ProbedAt.ShouldBe(Now);
    }

    private static GitHubCredential CreateGitHubCredential(string token) =>
        GitHubCredential.Create(
            AccountName.Create("test").ValueOrThrow(),
            new IssuedToken(token, new TokenExpiry.NotChecked()),
            BaseUrl.Create("https://github.com").ValueOrThrow());

    private static GitLabCredential CreateGitLabCredential() =>
        GitLabCredential.Create(
            AccountName.Create("test").ValueOrThrow(),
            new IssuedToken(FineGrainedToken, new TokenExpiry.NotChecked()),
            BaseUrl.Create("https://gitlab.com").ValueOrThrow());

    private static string FineGrainedToken => "github" + "_pat_" + "abc123";

    [Fact]
    public async Task WhenFineGrainedTokenLacksAdministrationAndWebhooks_DeniedNamesBothPermissions()
    {
        // Arrange
        MonitoredRepository repo = CreateRepo();
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(CreateGitHubCredential(FineGrainedToken)),
            writeProber: new MissingWriteProber(WritePermission.Administration, WritePermission.Webhooks));

        // Act
        await sut.EvaluateFullyAndStoreAsync(repo, Now, CancellationToken.None);

        // Assert
        repo.WriteProbeVerdict.ShouldBeOfType<WriteProbeVerdict.Denied>()
            .MissingPermissions.ShouldBe(["administration", "repository_hooks"]);
    }

    [Theory]
    [InlineData("ghp_")]
    [InlineData("gho_")]
    [InlineData("ghu_")]
    [InlineData("")]
    public async Task WhenGitHubTokenIsNotFineGrained_DeniedWithNoMissingPermissionsAndNoProbe(string prefix)
    {
        // Arrange
        MonitoredRepository repo = CreateRepo();
        CountingWriteProber writeProber = new();
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(CreateGitHubCredential(prefix + "classic")),
            writeProber: writeProber);

        // Act
        await sut.EvaluateFullyAndStoreAsync(repo, Now, CancellationToken.None);

        // Assert
        repo.ShouldSatisfyAllConditions(
            () => repo.WriteProbeVerdict.ShouldBeOfType<WriteProbeVerdict.Denied>().MissingPermissions.ShouldBeEmpty(),
            () => writeProber.Calls.ShouldBe(0));
    }

    [Fact]
    public async Task WhenGitLabCanPushReturnsFalse_DeniedNamesTheMaintainerRole()
    {
        // Arrange
        MonitoredRepository repo = CreateRepo();
        BranchProtection protection = new("main", RejectDirectPushes: true, RejectForcePushes: true, RejectDeletion: true);
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(CreateGitLabCredential()),
            providerFactory: new StubProviderFactory(Result<BranchProtection>.Ok(protection), canPushResult: Result<bool>.Ok(false)));

        // Act
        await sut.EvaluateFullyAndStoreAsync(repo, Now, CancellationToken.None);

        // Assert
        repo.WriteProbeVerdict.ShouldBeOfType<WriteProbeVerdict.Denied>()
            .MissingPermissions.ShouldBe(["maintainer_role"]);
    }

    private static RepositoryEligibilityEvaluator CreateGitLabSut(
        FakeGitLabTokenGrantReader grantReader,
        bool canPush = true) =>
        CreateSut(
            resolver: new StubCredentialResolver(CreateGitLabCredential()),
            providerFactory: new StubProviderFactory(
                Result<BranchProtection>.Ok(new BranchProtection("main", RejectDirectPushes: true, RejectForcePushes: true, RejectDeletion: true)),
                canPushResult: Result<bool>.Ok(canPush)),
            gitLabGrantReader: grantReader);

    [Fact]
    public async Task WhenGitLabGrantConformsAndCoversTheProject_IsGranted()
    {
        // Arrange
        MonitoredRepository repo = CreateRepo();
        RepositoryEligibilityEvaluator sut = CreateGitLabSut(new FakeGitLabTokenGrantReader());

        // Act
        await sut.EvaluateFullyAndStoreAsync(repo, Now, CancellationToken.None);

        // Assert
        repo.WriteProbeVerdict.ShouldBeOfType<WriteProbeVerdict.Granted>();
    }

    [Fact]
    public async Task WhenGitLabGrantHoldsANotAllowedPermissionAndBroadReach_DeniedRecordsBoth()
    {
        // Arrange
        MonitoredRepository repo = CreateRepo();
        GitLabTokenGrant grant = GitLabTokenGrant.Create(
        [
            .. FakeGitLabTokenGrantReader.ConformingGrant(FakeGitLabTokenGrantReader.DefaultProjectId).Entries,
            new GitLabTokenGrantEntry("personal_projects", ["read_project"], ProjectId: null, GroupId: null),
            new GitLabTokenGrantEntry("user", ["delete_user"], ProjectId: null, GroupId: null),
        ]);
        RepositoryEligibilityEvaluator sut = CreateGitLabSut(new FakeGitLabTokenGrantReader
        {
            Self = Result<GitLabTokenSelf>.Ok(new GitLabTokenSelf.FineGrained(grant, new TokenExpiry.Never())),
        });

        // Act
        await sut.EvaluateFullyAndStoreAsync(repo, Now, CancellationToken.None);

        // Assert
        WriteProbeVerdict.Denied denied = repo.WriteProbeVerdict.ShouldBeOfType<WriteProbeVerdict.Denied>();
        denied.ShouldSatisfyAllConditions(
            () => denied.BroadReach.ShouldBe(["personal_projects"]),
            () => denied.NotAllowed.ShouldBe(["delete_user"]),
            () => denied.MissingPermissions.ShouldBeEmpty(),
            () => denied.WrongKind.ShouldBeNull());
    }

    [Fact]
    public async Task WhenGitLabGrantLacksAProjectPermission_DeniedNamesIt()
    {
        // Arrange
        MonitoredRepository repo = CreateRepo();
        GitLabTokenGrant grant = GitLabTokenGrant.Create(
        [
            new GitLabTokenGrantEntry(
                "selected_memberships",
                [.. TokenPermissions.GitLabGrantRequirements.Project.Where(p => p != "push_code")],
                FakeGitLabTokenGrantReader.DefaultProjectId,
                GroupId: null),
            new GitLabTokenGrantEntry("user", TokenPermissions.GitLabGrantRequirements.User, ProjectId: null, GroupId: null),
        ]);
        RepositoryEligibilityEvaluator sut = CreateGitLabSut(new FakeGitLabTokenGrantReader
        {
            Self = Result<GitLabTokenSelf>.Ok(new GitLabTokenSelf.FineGrained(grant, new TokenExpiry.Never())),
        });

        // Act
        await sut.EvaluateFullyAndStoreAsync(repo, Now, CancellationToken.None);

        // Assert
        repo.WriteProbeVerdict.ShouldBeOfType<WriteProbeVerdict.Denied>().MissingPermissions.ShouldBe(["push_code"]);
    }

    [Fact]
    public async Task WhenGitLabGrantLacksMarkdownUploadCreate_DeniedNamesIt()
    {
        // Arrange — the project permissions the list required before markdown uploads, plus read_label.
        MonitoredRepository repo = CreateRepo();
        GitLabTokenGrant grant = GitLabTokenGrant.Create(
        [
            new GitLabTokenGrantEntry(
                "selected_memberships",
                [
                    "read_project", "read_work_item", "create_work_item", "read_label", "read_merge_request",
                    "create_merge_request", "update_merge_request", "merge_merge_request", "read_pipeline", "read_job", "run_job",
                    "read_webhook", "create_webhook", "update_webhook", "delete_webhook", "trigger_webhook", "read_branch",
                    "create_branch", "delete_branch", "protect_branch", "read_protected_branch", "update_protected_branch",
                    "read_repository", "read_commit", "download_code", "push_code",
                ],
                FakeGitLabTokenGrantReader.DefaultProjectId,
                GroupId: null),
            new GitLabTokenGrantEntry("user", TokenPermissions.GitLabGrantRequirements.User, ProjectId: null, GroupId: null),
        ]);
        RepositoryEligibilityEvaluator sut = CreateGitLabSut(new FakeGitLabTokenGrantReader
        {
            Self = Result<GitLabTokenSelf>.Ok(new GitLabTokenSelf.FineGrained(grant, new TokenExpiry.Never())),
        });

        // Act
        await sut.EvaluateFullyAndStoreAsync(repo, Now, CancellationToken.None);

        // Assert
        repo.WriteProbeVerdict.ShouldBeOfType<WriteProbeVerdict.Denied>()
            .MissingPermissions.ShouldBe(["create_markdown_upload"]);
    }

    [Fact]
    public async Task WhenGitLabGrantLacksLabelRead_DeniedNamesIt()
    {
        // Arrange — exactly the project permissions the list required before label reads.
        MonitoredRepository repo = CreateRepo();
        GitLabTokenGrant grant = GitLabTokenGrant.Create(
        [
            new GitLabTokenGrantEntry(
                "selected_memberships",
                [
                    "read_project", "read_work_item", "create_work_item", "read_merge_request", "create_merge_request",
                    "update_merge_request", "merge_merge_request", "read_pipeline", "read_job", "run_job", "read_webhook",
                    "create_webhook", "update_webhook", "delete_webhook", "trigger_webhook", "read_branch", "create_branch",
                    "delete_branch", "protect_branch", "read_protected_branch", "update_protected_branch", "read_repository",
                    "read_commit", "download_code", "push_code", "create_markdown_upload",
                ],
                FakeGitLabTokenGrantReader.DefaultProjectId,
                GroupId: null),
            new GitLabTokenGrantEntry("user", TokenPermissions.GitLabGrantRequirements.User, ProjectId: null, GroupId: null),
        ]);
        RepositoryEligibilityEvaluator sut = CreateGitLabSut(new FakeGitLabTokenGrantReader
        {
            Self = Result<GitLabTokenSelf>.Ok(new GitLabTokenSelf.FineGrained(grant, new TokenExpiry.Never())),
        });

        // Act
        await sut.EvaluateFullyAndStoreAsync(repo, Now, CancellationToken.None);

        // Assert
        repo.WriteProbeVerdict.ShouldBeOfType<WriteProbeVerdict.Denied>()
            .MissingPermissions.ShouldBe(["read_label"]);
    }

    [Fact]
    public async Task WhenNoGitLabProjectEntryTargetsTheRepository_DeniedNamesSelectedProjects()
    {
        // Arrange
        MonitoredRepository repo = CreateRepo();
        RepositoryEligibilityEvaluator sut = CreateGitLabSut(new FakeGitLabTokenGrantReader { ProjectId = Result<int>.Ok(7) });

        // Act
        await sut.EvaluateFullyAndStoreAsync(repo, Now, CancellationToken.None);

        // Assert
        repo.WriteProbeVerdict.ShouldBeOfType<WriteProbeVerdict.Denied>().MissingPermissions.ShouldBe(["selected_projects"]);
    }

    private static FakeGitLabTokenGrantReader AllMembershipsReader(Result<int> projectId) =>
        new()
        {
            Self = Result<GitLabTokenSelf>.Ok(new GitLabTokenSelf.FineGrained(
                FakeGitLabTokenGrantReader.ConformingAllMembershipsGrant(),
                new TokenExpiry.Never())),
            ProjectId = projectId,
        };

    [Fact]
    public async Task WhenTheGitLabTokenReachesAllMembershipsAndResolvesTheProject_IsGranted()
    {
        // Arrange
        MonitoredRepository repo = CreateRepo();
        RepositoryEligibilityEvaluator sut = CreateGitLabSut(AllMembershipsReader(Result<int>.Ok(7)));

        // Act
        await sut.EvaluateFullyAndStoreAsync(repo, Now, CancellationToken.None);

        // Assert
        repo.WriteProbeVerdict.ShouldBeOfType<WriteProbeVerdict.Granted>();
    }

    [Theory]
    [InlineData(403)]
    [InlineData(404)]
    public async Task WhenTheGitLabTokenReachesAllMembershipsAndTheProjectIsHidden_DeniedNamesSelectedProjects(int status)
    {
        // Arrange
        MonitoredRepository repo = CreateRepo();
        RepositoryEligibilityEvaluator sut = CreateGitLabSut(
            AllMembershipsReader(Result<int>.Fail(GitLabErrors.UnexpectedStatusCode(status))));

        // Act
        await sut.EvaluateFullyAndStoreAsync(repo, Now, CancellationToken.None);

        // Assert
        repo.WriteProbeVerdict.ShouldBeOfType<WriteProbeVerdict.Denied>().MissingPermissions.ShouldBe(["selected_projects"]);
    }

    [Fact]
    public async Task WhenTheGitLabTokenReachesAllMembershipsAndTheRoleIsBelowMaintainer_DeniedNamesTheMaintainerRole()
    {
        // Arrange
        MonitoredRepository repo = CreateRepo();
        RepositoryEligibilityEvaluator sut = CreateGitLabSut(AllMembershipsReader(Result<int>.Ok(7)), canPush: false);

        // Act
        await sut.EvaluateFullyAndStoreAsync(repo, Now, CancellationToken.None);

        // Assert
        repo.WriteProbeVerdict.ShouldBeOfType<WriteProbeVerdict.Denied>().MissingPermissions.ShouldBe(["maintainer_role"]);
    }

    [Fact]
    public async Task WhenTheGitLabProjectIsHiddenFromTheToken_DeniedNamesSelectedProjects()
    {
        // Arrange
        MonitoredRepository repo = CreateRepo();
        RepositoryEligibilityEvaluator sut = CreateGitLabSut(new FakeGitLabTokenGrantReader
        {
            ProjectId = Result<int>.Fail(GitLabErrors.UnexpectedStatusCode(404)),
        });

        // Act
        await sut.EvaluateFullyAndStoreAsync(repo, Now, CancellationToken.None);

        // Assert
        repo.WriteProbeVerdict.ShouldBeOfType<WriteProbeVerdict.Denied>().MissingPermissions.ShouldBe(["selected_projects"]);
    }

    [Fact]
    public async Task WhenTheGitLabTokenIsOfTheWrongKind_DeniedRecordsTheKind()
    {
        // Arrange
        MonitoredRepository repo = CreateRepo();
        RepositoryEligibilityEvaluator sut = CreateGitLabSut(new FakeGitLabTokenGrantReader
        {
            Self = Result<GitLabTokenSelf>.Ok(new GitLabTokenSelf.OfWrongKind(WrongTokenKind.GitLabLegacy, new TokenExpiry.Never())),
        });

        // Act
        await sut.EvaluateFullyAndStoreAsync(repo, Now, CancellationToken.None);

        // Assert
        WriteProbeVerdict.Denied denied = repo.WriteProbeVerdict.ShouldBeOfType<WriteProbeVerdict.Denied>();
        denied.ShouldSatisfyAllConditions(
            () => denied.WrongKind.ShouldBe("gitlab-legacy"),
            () => denied.MissingPermissions.ShouldBeEmpty());
    }

    [Fact]
    public async Task WhenTheGitLabTokenCannotReadItself_DeniedNamesPersonalAccessTokenRead()
    {
        // Arrange
        MonitoredRepository repo = CreateRepo();
        RepositoryEligibilityEvaluator sut = CreateGitLabSut(new FakeGitLabTokenGrantReader
        {
            Self = Result<GitLabTokenSelf>.Ok(new GitLabTokenSelf.CannotReadItself()),
        });

        // Act
        await sut.EvaluateFullyAndStoreAsync(repo, Now, CancellationToken.None);

        // Assert
        repo.WriteProbeVerdict.ShouldBeOfType<WriteProbeVerdict.Denied>()
            .MissingPermissions.ShouldBe(["read_personal_access_token"]);
    }

    [Fact]
    public async Task WhenTheGitLabGrantCannotBeRead_IsUnknown()
    {
        // Arrange
        MonitoredRepository repo = CreateRepo();
        RepositoryEligibilityEvaluator sut = CreateGitLabSut(new FakeGitLabTokenGrantReader
        {
            Self = Result<GitLabTokenSelf>.Fail(GitLabErrors.UnexpectedStatusCode(502)),
        });

        // Act
        await sut.EvaluateFullyAndStoreAsync(repo, Now, CancellationToken.None);

        // Assert
        repo.WriteProbeVerdict.ShouldBeOfType<WriteProbeVerdict.Unknown>().LastAttemptedAt.ShouldBe(Now);
    }

    [Fact]
    public async Task WhenGitHubProbeIsGranted_VerdictCarriesTheGitHubPermissionListVersion()
    {
        // Arrange
        MonitoredRepository repo = CreateRepo();
        BranchProtection protection = new("main", RejectDirectPushes: true, RejectForcePushes: true, RejectDeletion: true);
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(CreateGitHubCredential(FineGrainedToken)),
            providerFactory: new StubProviderFactory(Result<BranchProtection>.Ok(protection)),
            writeProber: new GrantedWriteProber());

        // Act
        await sut.EvaluateFullyAndStoreAsync(repo, Now, CancellationToken.None);

        // Assert
        repo.WriteProbeVerdict.PermissionListVersion.ShouldBe(TokenPermissions.VersionFor(ProviderTypes.GitHub));
    }

    [Fact]
    public async Task WhenGitLabCanPushReturnsFalse_VerdictCarriesTheGitLabPermissionListVersion()
    {
        // Arrange
        MonitoredRepository repo = CreateRepo();
        BranchProtection protection = new("main", RejectDirectPushes: true, RejectForcePushes: true, RejectDeletion: true);
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(CreateGitLabCredential()),
            providerFactory: new StubProviderFactory(Result<BranchProtection>.Ok(protection), canPushResult: Result<bool>.Ok(false)));

        // Act
        await sut.EvaluateFullyAndStoreAsync(repo, Now, CancellationToken.None);

        // Assert
        repo.WriteProbeVerdict.PermissionListVersion.ShouldBe(TokenPermissions.VersionFor(ProviderTypes.GitLab));
    }

    [Fact]
    public async Task WhenWriteProberThrows_UnknownVerdictCarriesThePermissionListVersion()
    {
        // Arrange
        MonitoredRepository repo = CreateRepo();
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(CreateGitHubCredential(FineGrainedToken)),
            writeProber: new ThrowingWriteProber());

        // Act
        await sut.EvaluateFullyAndStoreAsync(repo, Now, CancellationToken.None);

        // Assert
        repo.WriteProbeVerdict.ShouldBeOfType<WriteProbeVerdict.Unknown>()
            .PermissionListVersion.ShouldBe(TokenPermissions.VersionFor(ProviderTypes.GitHub));
    }

    [Fact]
    public async Task WhenGitLabCredentialCoversRepo_AndCanPushFails_SetsEligibilityToUnreachable()
    {
        // Arrange
        MonitoredRepository repo = CreateRepo();
        GitLabCredential credential = GitLabCredential.Create(
            AccountName.Create("test").ValueOrThrow(),
            new IssuedToken(FineGrainedToken, new TokenExpiry.NotChecked()),
            BaseUrl.Create("https://gitlab.com").ValueOrThrow());
        BranchProtection protection = new("main", RejectDirectPushes: true, RejectForcePushes: true, RejectDeletion: true);
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(credential),
            providerFactory: new StubProviderFactory(
                Result<BranchProtection>.Ok(protection),
                canPushResult: Result<bool>.Fail(new Error("Provider.Error", "Upstream error"))));

        // Act
        await sut.EvaluateFullyAndStoreAsync(repo, Now, CancellationToken.None);

        // Assert
        repo.Eligibility.ShouldBeOfType<RepositoryEligibility.Unreachable>();
    }

    [Fact]
    public async Task WhenGitLabProviderCanPushFails_SetsWriteProbeVerdictToUnknownWithAttemptTimestamp()
    {
        // Arrange
        MonitoredRepository repo = CreateRepo();
        GitLabCredential credential = GitLabCredential.Create(
            AccountName.Create("test").ValueOrThrow(),
            new IssuedToken(FineGrainedToken, new TokenExpiry.NotChecked()),
            BaseUrl.Create("https://gitlab.com").ValueOrThrow());
        BranchProtection protection = new("main", RejectDirectPushes: true, RejectForcePushes: true, RejectDeletion: true);
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(credential),
            providerFactory: new StubProviderFactory(
                Result<BranchProtection>.Ok(protection),
                canPushResult: Result<bool>.Fail(new Error("Provider.Error", "Upstream error"))));

        // Act
        await sut.EvaluateFullyAndStoreAsync(repo, Now, CancellationToken.None);

        // Assert
        WriteProbeVerdict.Unknown unknown = repo.WriteProbeVerdict.ShouldBeOfType<WriteProbeVerdict.Unknown>();
        unknown.LastAttemptedAt.ShouldBe(Now);
    }

    [Fact]
    public async Task WhenGitLabCanPushThrows_SetsEligibilityToUnreachable()
    {
        // Arrange
        MonitoredRepository repo = CreateRepo();
        GitLabCredential credential = GitLabCredential.Create(
            AccountName.Create("test").ValueOrThrow(),
            new IssuedToken(FineGrainedToken, new TokenExpiry.NotChecked()),
            BaseUrl.Create("https://gitlab.com").ValueOrThrow());
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(credential),
            providerFactory: new ThrowingCanPushProviderFactory());

        // Act
        await sut.EvaluateFullyAndStoreAsync(repo, Now, CancellationToken.None);

        // Assert
        repo.Eligibility.ShouldBeOfType<RepositoryEligibility.Unreachable>();
    }

    [Fact]
    public async Task WhenGitLabCanPushThrows_SetsWriteProbeVerdictToUnknownWithAttemptTimestamp()
    {
        // Arrange
        MonitoredRepository repo = CreateRepo();
        GitLabCredential credential = GitLabCredential.Create(
            AccountName.Create("test").ValueOrThrow(),
            new IssuedToken(FineGrainedToken, new TokenExpiry.NotChecked()),
            BaseUrl.Create("https://gitlab.com").ValueOrThrow());
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(credential),
            providerFactory: new ThrowingCanPushProviderFactory());

        // Act
        await sut.EvaluateFullyAndStoreAsync(repo, Now, CancellationToken.None);

        // Assert
        WriteProbeVerdict.Unknown unknown = repo.WriteProbeVerdict.ShouldBeOfType<WriteProbeVerdict.Unknown>();
        unknown.LastAttemptedAt.ShouldBe(Now);
    }

    [Fact]
    public async Task WhenGitLabCredentialCoversRepo_AndCanPushReturnsTrue_AndBranchProtectionPasses_SetsEligibilityToEligible()
    {
        // Arrange
        MonitoredRepository repo = CreateRepo();
        GitLabCredential credential = GitLabCredential.Create(
            AccountName.Create("test").ValueOrThrow(),
            new IssuedToken(FineGrainedToken, new TokenExpiry.NotChecked()),
            BaseUrl.Create("https://gitlab.com").ValueOrThrow());
        BranchProtection protection = new("main", RejectDirectPushes: true, RejectForcePushes: true, RejectDeletion: true);
        StubProviderFactory factory = new(
            Result<BranchProtection>.Ok(protection),
            canPushResult: Result<bool>.Ok(true));
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(credential),
            providerFactory: factory);

        // Act
        await sut.EvaluateFullyAndStoreAsync(repo, Now, CancellationToken.None);

        // Assert
        repo.Eligibility.ShouldBeOfType<RepositoryEligibility.Eligible>();
        factory.CreatedProvider.ShouldNotBeNull();
        factory.CreatedProvider!.BranchProtectionWasCalled.ShouldBeTrue();
        repo.WriteProbeVerdict.ShouldBeOfType<WriteProbeVerdict.Granted>();
    }

    [Fact]
    public async Task WhenCredentialCoversRepo_AndProviderReturnsDirectPushesViolation_SetsEligibilityToIneligible()
    {
        // Arrange
        MonitoredRepository repo = CreateRepo();
        BranchProtection protection = new("main", RejectDirectPushes: false, RejectForcePushes: true, RejectDeletion: true);
        GitHubCredential credential = GitHubCredential.Create(
            AccountName.Create("test").ValueOrThrow(),
            new IssuedToken(FineGrainedToken, new TokenExpiry.NotChecked()),
            BaseUrl.Create("https://github.com").ValueOrThrow());
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(credential),
            providerFactory: new StubProviderFactory(Result<BranchProtection>.Ok(protection)));

        // Act
        await sut.EvaluateFullyAndStoreAsync(repo, Now, CancellationToken.None);

        // Assert
        RepositoryEligibility.Ineligible ineligible = repo.Eligibility.ShouldBeOfType<RepositoryEligibility.Ineligible>();
        ineligible.Violations.ShouldContain(v => v.Rule == EligibilityViolation.AllowDirectPushesRule);
    }

    [Fact]
    public async Task WhenCredentialCoversRepo_AndProviderReturnsForcePushesViolation_SetsEligibilityToIneligible()
    {
        // Arrange
        MonitoredRepository repo = CreateRepo();
        BranchProtection protection = new("main", RejectDirectPushes: true, RejectForcePushes: false, RejectDeletion: true);
        GitHubCredential credential = GitHubCredential.Create(
            AccountName.Create("test").ValueOrThrow(),
            new IssuedToken(FineGrainedToken, new TokenExpiry.NotChecked()),
            BaseUrl.Create("https://github.com").ValueOrThrow());
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(credential),
            providerFactory: new StubProviderFactory(Result<BranchProtection>.Ok(protection)));

        // Act
        await sut.EvaluateFullyAndStoreAsync(repo, Now, CancellationToken.None);

        // Assert
        RepositoryEligibility.Ineligible ineligible = repo.Eligibility.ShouldBeOfType<RepositoryEligibility.Ineligible>();
        ineligible.Violations.ShouldContain(v => v.Rule == EligibilityViolation.AllowForcePushesRule);
    }

    [Fact]
    public async Task WhenCredentialCoversRepo_AndProviderReturnsDeletionViolation_SetsEligibilityToIneligible()
    {
        // Arrange
        MonitoredRepository repo = CreateRepo();
        BranchProtection protection = new("main", RejectDirectPushes: true, RejectForcePushes: true, RejectDeletion: false);
        GitHubCredential credential = GitHubCredential.Create(
            AccountName.Create("test").ValueOrThrow(),
            new IssuedToken(FineGrainedToken, new TokenExpiry.NotChecked()),
            BaseUrl.Create("https://github.com").ValueOrThrow());
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(credential),
            providerFactory: new StubProviderFactory(Result<BranchProtection>.Ok(protection)));

        // Act
        await sut.EvaluateFullyAndStoreAsync(repo, Now, CancellationToken.None);

        // Assert
        RepositoryEligibility.Ineligible ineligible = repo.Eligibility.ShouldBeOfType<RepositoryEligibility.Ineligible>();
        ineligible.Violations.ShouldContain(v => v.Rule == EligibilityViolation.AllowDeletionRule);
    }

    [Fact]
    public async Task WhenCredentialCoversRepo_AndProviderFails_SetsEligibilityToUnreachable()
    {
        // Arrange
        MonitoredRepository repo = CreateRepo();
        GitHubCredential credential = GitHubCredential.Create(
            AccountName.Create("test").ValueOrThrow(),
            new IssuedToken(FineGrainedToken, new TokenExpiry.NotChecked()),
            BaseUrl.Create("https://github.com").ValueOrThrow());
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(credential),
            providerFactory: new StubProviderFactory(
                Result<BranchProtection>.Fail(new Error("Provider.Error", "Unreachable"))));

        // Act
        await sut.EvaluateFullyAndStoreAsync(repo, Now, CancellationToken.None);

        // Assert
        repo.Eligibility.ShouldBeOfType<RepositoryEligibility.Unreachable>();
    }

    [Fact]
    public async Task WhenGetBranchProtectionThrows_SetsEligibilityToUnreachable()
    {
        // Arrange
        MonitoredRepository repo = CreateRepo();
        GitHubCredential credential = GitHubCredential.Create(
            AccountName.Create("test").ValueOrThrow(),
            new IssuedToken(FineGrainedToken, new TokenExpiry.NotChecked()),
            BaseUrl.Create("https://github.com").ValueOrThrow());
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(credential),
            providerFactory: new ThrowingBranchProtectionProviderFactory());

        // Act
        await sut.EvaluateFullyAndStoreAsync(repo, Now, CancellationToken.None);

        // Assert
        repo.Eligibility.ShouldBeOfType<RepositoryEligibility.Unreachable>();
    }

    // Returns null — simulates no credential covering the repository
    private const string SourceUrl = "https://github.com/api/packages/index.json";

    private static MonitoredRepository CreateRepoDeclaringUncheckedSource()
    {
        MonitoredRepository repo = CreateRepo();
        repo.RecordRootListing(
            new RootNuGetConfig.Declared("sha", "<configuration />", [DeclaredPackageSource.Create("feed", SourceUrl).ValueOrThrow()]),
            listingETag: null);
        return repo;
    }

    private static GitHubCredential UsableCredential() =>
        GitHubCredential.Create(AccountName.Create("test").ValueOrThrow(), new IssuedToken(FineGrainedToken, new TokenExpiry.NotChecked()), BaseUrl.Create("https://github.com").ValueOrThrow());

    [Fact]
    public async Task WhenPushIsDeniedAndASourceIsUnreadable_ListsBothViolations()
    {
        // Arrange
        MonitoredRepository repo = CreateRepoDeclaringUncheckedSource();
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(UsableCredential()),
            providerFactory: new NullProviderFactory(),
            writeProber: new MissingWriteProber(WritePermission.Contents));

        // Act
        await sut.EvaluateFullyAndStoreAsync(repo, Now, CancellationToken.None);

        // Assert
        RepositoryEligibility.Ineligible ineligible = repo.Eligibility.ShouldBeOfType<RepositoryEligibility.Ineligible>();
        ineligible.Violations.Select(v => v.Rule).ShouldBe(["cannot-push:owner/repo", "package-source-unreachable:" + SourceUrl]);
    }

    [Fact]
    public async Task WhenTheWriteProbeThrowsAndASourceIsUnreadable_SetsIneligibleRatherThanUnreachable()
    {
        // Arrange
        MonitoredRepository repo = CreateRepoDeclaringUncheckedSource();
        RepositoryEligibilityEvaluator sut = CreateSut(
            resolver: new StubCredentialResolver(UsableCredential()),
            providerFactory: new NullProviderFactory(),
            writeProber: new ThrowingWriteProber());

        // Act
        await sut.EvaluateFullyAndStoreAsync(repo, Now, CancellationToken.None);

        // Assert
        RepositoryEligibility.Ineligible ineligible = repo.Eligibility.ShouldBeOfType<RepositoryEligibility.Ineligible>();
        ineligible.Violations.ShouldHaveSingleItem().Rule.ShouldBe("package-source-unreachable:" + SourceUrl);
        repo.WriteProbeVerdict.ShouldBeOfType<WriteProbeVerdict.Unknown>();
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
            throw new InvalidOperationException("Provider factory must not be called when no credential covers the repo.");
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

        public StubProvider? CreatedProvider { get; private set; }

        public IIssueProvider CreateProvider(Credential credential, string token)
        {
            StubProvider provider = new(branchProtectionResult, _canPushResult);
            CreatedProvider = provider;
            return provider;
        }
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

        public bool BranchProtectionWasCalled { get; private set; }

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
        {
            BranchProtectionWasCalled = true;
            return Task.FromResult(branchProtectionResult);
        }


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

    private sealed class ThrowingCanPushProviderFactory : IIssueProviderFactory
    {
        public IIssueProvider CreateProvider(Credential credential, string token) =>
            new ThrowingCanPushProvider();

        private sealed class ThrowingCanPushProvider : IIssueProvider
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
                => Task.FromResult(Result<BranchProtection>.Ok(
                    new BranchProtection("main", true, true, true)));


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
                => throw new HttpRequestException("Connection refused");

            public Task<Result<Checks>> GetChecksAsync(
                RepositorySlug slug,
                string pullRequestUrl,
                CancellationToken cancellationToken)
                => Task.FromResult(Result<Checks>.Ok(new Checks.NoneDetected()));
        }
    }

    // Always returns Granted — default for tests that don't exercise the probe outcome
    private sealed class GrantedWriteProber : IGitHubWriteProber
    {
        public Task<Result<WritePermissionProbeResult>> ProbeWriteAccessAsync(
            Uri apiBaseUrl,
            RepositorySlug slug,
            string token,
            CancellationToken cancellationToken)
            => Task.FromResult(Result<WritePermissionProbeResult>.Ok(new WritePermissionProbeResult.Granted()));
    }

    private sealed class CountingWriteProber : IGitHubWriteProber
    {
        public int Calls { get; private set; }

        public Task<Result<WritePermissionProbeResult>> ProbeWriteAccessAsync(
            Uri apiBaseUrl,
            RepositorySlug slug,
            string token,
            CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(Result<WritePermissionProbeResult>.Ok(new WritePermissionProbeResult.Granted()));
        }
    }

    // Returns Missing with the given permission — simulates insufficient write access
    private sealed class MissingWriteProber(params WritePermission[] permissions) : IGitHubWriteProber
    {
        public Task<Result<WritePermissionProbeResult>> ProbeWriteAccessAsync(
            Uri apiBaseUrl,
            RepositorySlug slug,
            string token,
            CancellationToken cancellationToken)
            => Task.FromResult(
                Result<WritePermissionProbeResult>.Ok(new WritePermissionProbeResult.Missing(permissions)));
    }

    // Returns transport failure — simulates unreachable GitHub API
    private sealed class FailingWriteProber : IGitHubWriteProber
    {
        public Task<Result<WritePermissionProbeResult>> ProbeWriteAccessAsync(
            Uri apiBaseUrl,
            RepositorySlug slug,
            string token,
            CancellationToken cancellationToken)
            => Task.FromResult(
                Result<WritePermissionProbeResult>.Fail(new Error("GitHub.Unreachable", "Transport failure")));
    }

    // Returns rate-limit exhaustion failure — simulates a 403 with X-RateLimit-Remaining: 0
    private sealed class RateLimitedWriteProber : IGitHubWriteProber
    {
        public Task<Result<WritePermissionProbeResult>> ProbeWriteAccessAsync(
            Uri apiBaseUrl,
            RepositorySlug slug,
            string token,
            CancellationToken cancellationToken)
            => Task.FromResult(
                Result<WritePermissionProbeResult>.Fail(GitHubErrors.RateLimitExhausted));
    }

    // Throws — simulates a transient exception from the GitHub write probe
    private sealed class ThrowingWriteProber : IGitHubWriteProber
    {
        public Task<Result<WritePermissionProbeResult>> ProbeWriteAccessAsync(
            Uri apiBaseUrl,
            RepositorySlug slug,
            string token,
            CancellationToken cancellationToken)
            => throw new HttpRequestException("Connection refused");
    }
}
