using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Eligibility;
using Foundry.Modules.Monitoring.Features.Providers;
using Foundry.Modules.Monitoring.Infrastructure.GitHub;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.UnitTests.Fakes.Monitoring;

using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Features.Eligibility.BranchRuleEnforcerTests;

public sealed class WriteOwedRulesAsync
{
    private const string AccountToken = "ghp_account";

    private static readonly DateTimeOffset Now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    private static readonly RepositoryEligibility MissingRules = new RepositoryEligibility.Ineligible(
    [
        EligibilityViolation.AllowDirectPushes(),
        EligibilityViolation.AllowForcePushes(),
        EligibilityViolation.AllowDeletion(),
    ]);

    private static GitHubCredential CreateAccount() =>
        GitHubCredential.Create(
            AccountName.Create("acct").ValueOrThrow(),
            new IssuedToken(AccountToken, new TokenExpiry.NotChecked()),
            BaseUrl.Create("https://github.com").ValueOrThrow());

    private static MonitoredRepository OwingRepository(RepositoryEligibility? eligibility = null)
    {
        MonitoredRepository repository = MonitoredRepository.Create(
                RepositorySlug.Create("owner/repo").ValueOrThrow(),
                "github.com",
                pollInterval: null,
                applyBranchRules: true)
            .ValueOrThrow();
        repository.RecordBranchRulesAvailability(unavailableOnPlan: true, rulesMissing: false);
        repository.RecordBranchRulesAvailability(unavailableOnPlan: false, rulesMissing: true);
        repository.SetEligibility(eligibility ?? MissingRules);
        return repository;
    }

    private static BranchRuleEnforcer CreateSut(
        ScriptedEvaluator evaluator,
        RecordingProviderFactory factory,
        Credential? account = null) =>
        new(evaluator, factory, new FixedCredentialResolver(account ?? CreateAccount()), NullLogger<BranchRuleEnforcer>.Instance);

    [Fact]
    public async Task WhenOwedAndTheWriteTakesEffect_WritesWithTheAccountTokenReReadsAndOwesNothing()
    {
        // Arrange
        ScriptedEvaluator evaluator = new(MissingRules, reReadEligibility: new RepositoryEligibility.Eligible());
        RecordingProviderFactory factory = new(Result.Ok());
        BranchRuleEnforcer sut = CreateSut(evaluator, factory);
        MonitoredRepository repository = OwingRepository();

        // Act
        await sut.WriteOwedRulesAsync(repository, Now, CancellationToken.None);

        // Assert
        repository.ShouldSatisfyAllConditions(
            () => factory.TokensUsed.ShouldBe([AccountToken]),
            () => factory.Provider.ApplyCalls.ShouldBe(1),
            () => evaluator.BranchRuleEvaluations.ShouldBe(1),
            () => evaluator.FullEvaluations.ShouldBe(0),
            () => repository.Eligibility.ShouldBeOfType<RepositoryEligibility.Eligible>(),
            () => repository.BranchRulesWriteOwed.ShouldBeFalse());
    }

    [Fact]
    public async Task WhenTheWriteFailsTransiently_KeepsItOwedAndStampsTheFailure()
    {
        // Arrange
        ScriptedEvaluator evaluator = new(MissingRules);
        RecordingProviderFactory factory = new(Result.Fail(GitHubErrors.RateLimitExhausted));
        BranchRuleEnforcer sut = CreateSut(evaluator, factory);
        MonitoredRepository repository = OwingRepository();

        // Act
        await sut.WriteOwedRulesAsync(repository, Now, CancellationToken.None);

        // Assert
        repository.ShouldSatisfyAllConditions(
            () => repository.BranchRulesWriteOwed.ShouldBeTrue(),
            () => repository.BranchRulesWriteFailedAt.ShouldBe(Now),
            () => repository.BranchRulesWriteRefusedAt.ShouldBeNull(),
            () => evaluator.BranchRuleEvaluations.ShouldBe(0));
    }

    [Fact]
    public async Task WhenTheWriteThrows_KeepsItOwedAndStampsTheFailure()
    {
        // Arrange
        ScriptedEvaluator evaluator = new(MissingRules);
        RecordingProviderFactory factory = new(new HttpRequestException("boom"));
        BranchRuleEnforcer sut = CreateSut(evaluator, factory);
        MonitoredRepository repository = OwingRepository();

        // Act
        await sut.WriteOwedRulesAsync(repository, Now, CancellationToken.None);

        // Assert
        repository.ShouldSatisfyAllConditions(
            () => repository.BranchRulesWriteOwed.ShouldBeTrue(),
            () => repository.BranchRulesWriteFailedAt.ShouldBe(Now));
    }

    [Fact]
    public async Task WhenTheWriteIsRefusedForPermission_DropsItAndRecordsTheRefusal()
    {
        // Arrange
        ScriptedEvaluator evaluator = new(MissingRules);
        RecordingProviderFactory factory = new(
            Result.Fail(BranchRuleWriteErrors.InsufficientPermission("needs Administration")));
        BranchRuleEnforcer sut = CreateSut(evaluator, factory);
        MonitoredRepository repository = OwingRepository();

        // Act
        await sut.WriteOwedRulesAsync(repository, Now, CancellationToken.None);

        // Assert
        repository.ShouldSatisfyAllConditions(
            () => repository.BranchRulesWriteOwed.ShouldBeFalse(),
            () => repository.BranchRulesWriteRefusedAt.ShouldBe(Now),
            () => repository.Eligibility.ShouldBe(MissingRules),
            () => evaluator.BranchRuleEvaluations.ShouldBe(0));
    }

    [Fact]
    public async Task WhenTheWriteSucceedsButTheReReadStillMissesRules_KeepsItOwedAndStampsTheFailure()
    {
        // Arrange
        ScriptedEvaluator evaluator = new(MissingRules, reReadEligibility: MissingRules);
        RecordingProviderFactory factory = new(Result.Ok());
        BranchRuleEnforcer sut = CreateSut(evaluator, factory);
        MonitoredRepository repository = OwingRepository();

        // Act
        await sut.WriteOwedRulesAsync(repository, Now, CancellationToken.None);

        // Assert
        repository.ShouldSatisfyAllConditions(
            () => repository.BranchRulesWriteOwed.ShouldBeTrue(),
            () => repository.BranchRulesWriteFailedAt.ShouldBe(Now));
    }

    [Fact]
    public async Task WhenTheReReadFails_KeepsItOwedAndStampsTheFailure()
    {
        // Arrange
        ScriptedEvaluator evaluator = new(
            MissingRules,
            reReadEligibility: new RepositoryEligibility.Unreachable(UnreachableReason.BranchRulesUnavailable));
        RecordingProviderFactory factory = new(Result.Ok());
        BranchRuleEnforcer sut = CreateSut(evaluator, factory);
        MonitoredRepository repository = OwingRepository();

        // Act
        await sut.WriteOwedRulesAsync(repository, Now, CancellationToken.None);

        // Assert
        repository.ShouldSatisfyAllConditions(
            () => repository.BranchRulesWriteOwed.ShouldBeTrue(),
            () => repository.BranchRulesWriteFailedAt.ShouldBe(Now));
    }

    [Fact]
    public async Task WhenAFailedWriteIsWithinItsCooldown_DoesNotWrite()
    {
        // Arrange
        ScriptedEvaluator evaluator = new(MissingRules);
        RecordingProviderFactory factory = new(Result.Ok());
        BranchRuleEnforcer sut = CreateSut(evaluator, factory);
        MonitoredRepository repository = OwingRepository();
        repository.RecordBranchRulesWriteFailed(Now);

        // Act
        await sut.WriteOwedRulesAsync(repository, Now + MonitoredRepository.WriteProbeCooldown, CancellationToken.None);

        // Assert
        factory.Provider.ApplyCalls.ShouldBe(0);
    }

    [Fact]
    public async Task WhenAFailedWriteIsPastItsCooldown_WritesAgain()
    {
        // Arrange
        ScriptedEvaluator evaluator = new(MissingRules, reReadEligibility: new RepositoryEligibility.Eligible());
        RecordingProviderFactory factory = new(Result.Ok());
        BranchRuleEnforcer sut = CreateSut(evaluator, factory);
        MonitoredRepository repository = OwingRepository();
        repository.RecordBranchRulesWriteFailed(Now);

        // Act
        await sut.WriteOwedRulesAsync(
            repository,
            Now + MonitoredRepository.WriteProbeCooldown + TimeSpan.FromSeconds(1),
            CancellationToken.None);

        // Assert
        repository.ShouldSatisfyAllConditions(
            () => factory.Provider.ApplyCalls.ShouldBe(1),
            () => repository.BranchRulesWriteOwed.ShouldBeFalse());
    }

    [Fact]
    public async Task WhenNothingIsOwed_DoesNotWrite()
    {
        // Arrange
        ScriptedEvaluator evaluator = new(MissingRules);
        RecordingProviderFactory factory = new(Result.Ok());
        FixedCredentialResolver resolver = new(CreateAccount());
        BranchRuleEnforcer sut = new(evaluator, factory, resolver, NullLogger<BranchRuleEnforcer>.Instance);
        MonitoredRepository repository = MonitoredRepository.Create(
                RepositorySlug.Create("owner/repo").ValueOrThrow(),
                "github.com",
                pollInterval: null,
                applyBranchRules: true)
            .ValueOrThrow();
        repository.SetEligibility(MissingRules);

        // Act
        await sut.WriteOwedRulesAsync(repository, Now, CancellationToken.None);

        // Assert
        repository.ShouldSatisfyAllConditions(
            () => factory.Provider.ApplyCalls.ShouldBe(0),
            () => resolver.Resolutions.ShouldBe(0));
    }

    public static TheoryData<RepositoryEligibility> NotWritableEligibilities => new()
    {
        new RepositoryEligibility.Ineligible(
            [EligibilityViolation.CannotPush(RepositorySlug.Create("owner/repo").ValueOrThrow()), EligibilityViolation.AllowDeletion()]),
        new RepositoryEligibility.Unreachable(UnreachableReason.RateLimited),
        new RepositoryEligibility.Ineligible([EligibilityViolation.NuGetConfigInvalid()]),
    };

    [Theory]
    [MemberData(nameof(NotWritableEligibilities))]
    public async Task WhenTheRulesAreNotTheOnlyBlocker_DoesNotWriteAndKeepsItOwed(RepositoryEligibility eligibility)
    {
        // Arrange
        ScriptedEvaluator evaluator = new(MissingRules);
        RecordingProviderFactory factory = new(Result.Ok());
        BranchRuleEnforcer sut = CreateSut(evaluator, factory);
        MonitoredRepository repository = OwingRepository(eligibility);

        // Act
        await sut.WriteOwedRulesAsync(repository, Now, CancellationToken.None);

        // Assert
        repository.ShouldSatisfyAllConditions(
            () => factory.Provider.ApplyCalls.ShouldBe(0),
            () => repository.BranchRulesWriteOwed.ShouldBeTrue(),
            () => repository.BranchRulesWriteFailedAt.ShouldBeNull());
    }

    [Fact]
    public async Task WhenPackageSourceViolationsSitBesideTheMissingRules_StillWrites()
    {
        // Arrange
        RepositoryEligibility mixed = new RepositoryEligibility.Ineligible(
            [EligibilityViolation.AllowDirectPushes(), EligibilityViolation.NuGetConfigInvalid()]);
        ScriptedEvaluator evaluator = new(mixed, reReadEligibility: new RepositoryEligibility.Ineligible([EligibilityViolation.NuGetConfigInvalid()]));
        RecordingProviderFactory factory = new(Result.Ok());
        BranchRuleEnforcer sut = CreateSut(evaluator, factory);
        MonitoredRepository repository = OwingRepository(mixed);

        // Act
        await sut.WriteOwedRulesAsync(repository, Now, CancellationToken.None);

        // Assert
        repository.ShouldSatisfyAllConditions(
            () => factory.Provider.ApplyCalls.ShouldBe(1),
            () => repository.BranchRulesWriteOwed.ShouldBeFalse());
    }

    [Fact]
    public async Task WhenNoAccountTokenIsReadable_DoesNotWriteAndKeepsItOwed()
    {
        // Arrange
        ScriptedEvaluator evaluator = new(MissingRules);
        RecordingProviderFactory factory = new(Result.Ok());
        GitHubCredential unreadable = GitHubCredential.CreateWithUnreadableToken(
            AccountName.Create("acct").ValueOrThrow(),
            BaseUrl.Create("https://github.com").ValueOrThrow());
        BranchRuleEnforcer sut = CreateSut(evaluator, factory, unreadable);
        MonitoredRepository repository = OwingRepository();

        // Act
        await sut.WriteOwedRulesAsync(repository, Now, CancellationToken.None);

        // Assert
        repository.ShouldSatisfyAllConditions(
            () => factory.TokensUsed.ShouldBeEmpty(),
            () => repository.BranchRulesWriteOwed.ShouldBeTrue());
    }
}
