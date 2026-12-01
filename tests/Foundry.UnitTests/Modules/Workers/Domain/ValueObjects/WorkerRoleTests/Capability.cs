using Foundry.Modules.Workers.Domain.ValueObjects;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Domain.ValueObjects.WorkerRoleTests;

public sealed class Capability
{
    [Fact]
    public void TheImplementRole_RunsWithFullCapability()
    {
        // Assert
        WorkerRole.Implement.Capability.ShouldBe(WorkerCapability.Full);
    }

    [Fact]
    public void TheTriageRole_RunsRestricted()
    {
        // Assert
        WorkerRole.Triage.Capability.ShouldBe(WorkerCapability.Restricted);
    }

    [Fact]
    public void TheReviewRole_RunsRestricted()
    {
        // Assert
        WorkerRole.Review.Capability.ShouldBe(WorkerCapability.Restricted);
    }

    [Fact]
    public void TheReviewRole_IsNamedReview()
    {
        // Assert
        WorkerRole.Review.Name.ShouldBe("review");
    }

    [Fact]
    public void EveryDispatchableRole_ListsTriageThenImplementThenReviewThenPostmortem()
    {
        // Assert
        WorkerRole.All.ShouldBe([WorkerRole.Triage, WorkerRole.Implement, WorkerRole.Review, WorkerRole.Postmortem]);
    }

    [Fact]
    public void ThePostmortemRole_RunsRestrictedWithNoPrincipleSections()
    {
        // Assert
        WorkerRole.Postmortem.Name.ShouldBe("postmortem");
        WorkerRole.Postmortem.Capability.ShouldBe(WorkerCapability.Restricted);
        WorkerRole.Postmortem.PrincipleSections.ShouldBe(PrincipleSectionSet.None);
    }

    [Theory]
    [InlineData("triage", true)]
    [InlineData("implement", true)]
    [InlineData("review", true)]
    [InlineData("postmortem", false)]
    public void EachRole_DeclaresWhetherItsRunClaimsItsIssue(string roleName, bool expected)
    {
        // Assert
        WorkerRole.FromStored(roleName).ClaimsIssue.ShouldBe(expected);
    }

    [Theory]
    [InlineData(WorkerCapability.Restricted, "restricted")]
    [InlineData(WorkerCapability.Full, "full")]
    public void EveryCapability_HasALowerCaseName(WorkerCapability capability, string expected)
    {
        // Assert
        capability.ToName().ShouldBe(expected);
    }
}
