using Foundry.Modules.Workers.Domain.ValueObjects;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Domain.ValueObjects.WorkerRoleTests;

public sealed class LanguageRules
{
    [Theory]
    [InlineData("triage", false)]
    [InlineData("implement", true)]
    [InlineData("review", true)]
    [InlineData("postmortem", false)]
    [InlineData("retrospective", false)]
    [InlineData("vetting", false)]
    public void EachDispatchableRole_DeclaresWhetherItCarriesLanguageRules(string roleName, bool expected)
    {
        // Assert
        WorkerRole.FromStored(roleName).CarriesLanguageRules.ShouldBe(expected);
    }

    [Fact]
    public void Review_CarriesLanguageRulesExactlyWhenImplementDoes()
    {
        // Assert
        WorkerRole.Review.CarriesLanguageRules.ShouldBe(WorkerRole.Implement.CarriesLanguageRules);
    }

    [Fact]
    public void WhenTheNameIsNoLongerARole_DoesNotCarryLanguageRules()
    {
        // Act
        WorkerRole role = WorkerRole.FromStored("retired-role");

        // Assert
        role.CarriesLanguageRules.ShouldBeFalse();
    }
}
