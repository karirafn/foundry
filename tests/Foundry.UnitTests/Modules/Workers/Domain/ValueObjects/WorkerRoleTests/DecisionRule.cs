using Foundry.Modules.Workers.Domain.ValueObjects;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Domain.ValueObjects.WorkerRoleTests;

public sealed class DecisionRule
{
    [Theory]
    [InlineData("triage", true)]
    [InlineData("implement", true)]
    [InlineData("review", true)]
    [InlineData("postmortem", false)]
    public void EachDispatchableRole_DeclaresWhetherItCarriesTheDecisionRule(string roleName, bool expected)
    {
        // Assert
        WorkerRole.FromStored(roleName).CarriesDecisionRule.ShouldBe(expected);
    }

    [Fact]
    public void WhenTheNameIsNoLongerARole_DoesNotCarryTheDecisionRule()
    {
        // Act
        WorkerRole role = WorkerRole.FromStored("retired-role");

        // Assert
        role.CarriesDecisionRule.ShouldBeFalse();
    }
}
