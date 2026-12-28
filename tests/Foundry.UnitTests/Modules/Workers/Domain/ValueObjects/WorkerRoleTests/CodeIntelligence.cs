using Foundry.Modules.Workers.Domain.ValueObjects;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Domain.ValueObjects.WorkerRoleTests;

public sealed class CodeIntelligence
{
    [Theory]
    [InlineData("triage", true)]
    [InlineData("implement", true)]
    [InlineData("review", true)]
    [InlineData("postmortem", false)]
    [InlineData("retrospective", false)]
    [InlineData("vetting", false)]
    public void EachDispatchableRole_DeclaresWhetherItLoadsCodeIntelligence(string roleName, bool expected)
    {
        // Assert
        WorkerRole.FromStored(roleName).LoadsCodeIntelligence.ShouldBe(expected);
    }

    [Fact]
    public void WhenTheNameIsNoLongerARole_DoesNotLoadCodeIntelligence()
    {
        // Act
        WorkerRole role = WorkerRole.FromStored("retired-role");

        // Assert
        role.LoadsCodeIntelligence.ShouldBeFalse();
    }
}
