using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Testing;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Domain.MonitoredRepositoryTests;

public sealed class OwedBranchRulesWrite
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);

    private static MonitoredRepository CreateRepository(bool applyBranchRules = true) =>
        MonitoredRepository.Create(
                RepositorySlug.Create("octocat/hello-world").ValueOrThrow(),
                "github.com",
                pollInterval: null,
                applyBranchRules: applyBranchRules)
            .ValueOrThrow();

    private static MonitoredRepository PlanLimitedRepository(bool applyBranchRules = true)
    {
        MonitoredRepository repository = CreateRepository(applyBranchRules);
        repository.RecordBranchRulesAvailability(unavailableOnPlan: true, rulesMissing: false);
        return repository;
    }

    private static MonitoredRepository OwingRepository()
    {
        MonitoredRepository repository = PlanLimitedRepository();
        repository.RecordBranchRulesAvailability(unavailableOnPlan: false, rulesMissing: true);
        return repository;
    }

    [Fact]
    public void WhenRulesBecomeOfferedAndAreMissingWithTheOptInOn_OwesTheWrite()
    {
        // Arrange
        MonitoredRepository repository = PlanLimitedRepository();

        // Act
        repository.RecordBranchRulesAvailability(unavailableOnPlan: false, rulesMissing: true);

        // Assert
        repository.BranchRulesWriteOwed.ShouldBeTrue();
        repository.IsDueForBranchRulesWrite(Now).ShouldBeTrue();
    }

    [Fact]
    public void WhenRulesBecomeOfferedWithTheOptInOff_OwesNothing()
    {
        // Arrange
        MonitoredRepository repository = PlanLimitedRepository(applyBranchRules: false);

        // Act
        repository.RecordBranchRulesAvailability(unavailableOnPlan: false, rulesMissing: true);

        // Assert
        repository.BranchRulesWriteOwed.ShouldBeFalse();
        repository.IsDueForBranchRulesWrite(Now).ShouldBeFalse();
    }

    [Fact]
    public void WhenRulesBecomeOfferedAndAreAlreadySufficient_OwesNothing()
    {
        // Arrange
        MonitoredRepository repository = PlanLimitedRepository();

        // Act
        repository.RecordBranchRulesAvailability(unavailableOnPlan: false, rulesMissing: false);

        // Assert
        repository.BranchRulesWriteOwed.ShouldBeFalse();
    }

    [Fact]
    public void WhenRulesWereNeverPlanLimitedAndAreMissing_OwesNothing()
    {
        // Arrange
        MonitoredRepository repository = CreateRepository();

        // Act
        repository.RecordBranchRulesAvailability(unavailableOnPlan: false, rulesMissing: true);

        // Assert
        repository.BranchRulesWriteOwed.ShouldBeFalse();
    }

    [Fact]
    public void WhenRulesAreRemovedAfterTheyWereWritten_OwesNothing()
    {
        // Arrange
        MonitoredRepository repository = OwingRepository();
        repository.RecordBranchRulesAvailability(unavailableOnPlan: false, rulesMissing: false);

        // Act
        repository.RecordBranchRulesAvailability(unavailableOnPlan: false, rulesMissing: true);

        // Assert
        repository.BranchRulesWriteOwed.ShouldBeFalse();
    }

    [Fact]
    public void WhenAnOwedRepositoryTurnsPlanLimitedAgain_DropsTheWrite()
    {
        // Arrange
        MonitoredRepository repository = OwingRepository();

        // Act
        repository.RecordBranchRulesAvailability(unavailableOnPlan: true, rulesMissing: false);

        // Assert
        repository.BranchRulesWriteOwed.ShouldBeFalse();
    }

    [Fact]
    public void WhenALaterReadStillFindsRulesMissing_KeepsTheWriteOwed()
    {
        // Arrange
        MonitoredRepository repository = OwingRepository();

        // Act
        repository.RecordBranchRulesAvailability(unavailableOnPlan: false, rulesMissing: true);

        // Assert
        repository.BranchRulesWriteOwed.ShouldBeTrue();
    }

    [Fact]
    public void WhenTheWriteFailed_KeepsItOwedAndWaitsTheCooldown()
    {
        // Arrange
        MonitoredRepository repository = OwingRepository();

        // Act
        repository.RecordBranchRulesWriteFailed(Now);

        // Assert
        repository.BranchRulesWriteOwed.ShouldBeTrue();
        repository.BranchRulesWriteFailedAt.ShouldBe(Now);
        repository.IsDueForBranchRulesWrite(Now + MonitoredRepository.WriteProbeCooldown).ShouldBeFalse();
        repository.IsDueForBranchRulesWrite(Now + MonitoredRepository.WriteProbeCooldown + TimeSpan.FromSeconds(1))
            .ShouldBeTrue();
    }

    [Fact]
    public void WhenTheWriteIsRefused_DropsItAndRecordsTheRefusal()
    {
        // Arrange
        MonitoredRepository repository = OwingRepository();
        repository.RecordBranchRulesWriteFailed(Now);

        // Act
        repository.RecordBranchRulesWriteRefused(Now);

        // Assert
        repository.BranchRulesWriteOwed.ShouldBeFalse();
        repository.BranchRulesWriteFailedAt.ShouldBeNull();
        repository.BranchRulesWriteRefusedAt.ShouldBe(Now);
        repository.IsDueForBranchRulesWrite(Now.AddDays(1)).ShouldBeFalse();
    }

    [Fact]
    public void WhenRulesAreReadAsSufficientAfterARefusal_ClearsTheRefusal()
    {
        // Arrange
        MonitoredRepository repository = OwingRepository();
        repository.RecordBranchRulesWriteRefused(Now);

        // Act
        repository.RecordBranchRulesAvailability(unavailableOnPlan: false, rulesMissing: false);

        // Assert
        repository.BranchRulesWriteRefusedAt.ShouldBeNull();
    }

    [Fact]
    public void WhenThePlanLimitReturnsAfterARefusal_ClearsTheRefusal()
    {
        // Arrange
        MonitoredRepository repository = OwingRepository();
        repository.RecordBranchRulesWriteRefused(Now);

        // Act
        repository.RecordBranchRulesAvailability(unavailableOnPlan: true, rulesMissing: false);

        // Assert
        repository.BranchRulesWriteRefusedAt.ShouldBeNull();
    }

    [Fact]
    public void WhenRulesAreStillMissingAfterARefusal_KeepsTheRefusalAndOwesNothing()
    {
        // Arrange
        MonitoredRepository repository = OwingRepository();
        repository.RecordBranchRulesWriteRefused(Now);

        // Act
        repository.RecordBranchRulesAvailability(unavailableOnPlan: false, rulesMissing: true);

        // Assert
        repository.BranchRulesWriteRefusedAt.ShouldBe(Now);
        repository.BranchRulesWriteOwed.ShouldBeFalse();
    }

    [Fact]
    public void WhenRestored_OwesNothingAndHoldsNoRefusal()
    {
        // Arrange
        MonitoredRepository owing = OwingRepository();
        owing.RecordBranchRulesWriteFailed(Now);
        MonitoredRepository refused = OwingRepository();
        refused.RecordBranchRulesWriteRefused(Now);
        owing.Remove(Now);
        refused.Remove(Now);

        // Act
        owing.Restore(null, 0, 1, applyBranchRules: true, true, false, true);
        refused.Restore(null, 0, 1, applyBranchRules: true, true, false, true);

        // Assert
        owing.BranchRulesWriteOwed.ShouldBeFalse();
        owing.BranchRulesWriteFailedAt.ShouldBeNull();
        refused.BranchRulesWriteRefusedAt.ShouldBeNull();
    }
}
