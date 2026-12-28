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
    public void EveryDispatchableRole_ListsTriageThenImplementThenReviewThenPostmortemThenRetrospectiveThenVetting()
    {
        // Assert
        WorkerRole.All.ShouldBe([WorkerRole.Triage, WorkerRole.Implement, WorkerRole.Review, WorkerRole.Postmortem, WorkerRole.Retrospective, WorkerRole.Vetting]);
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
    [InlineData("retrospective", false)]
    [InlineData("vetting", false)]
    public void EachRole_DeclaresWhetherItsRunClaimsItsIssue(string roleName, bool expected)
    {
        // Assert
        WorkerRole.FromStored(roleName).ClaimsIssue.ShouldBe(expected);
    }

    [Fact]
    public void TheRetrospectiveRole_RunsRestrictedWithNoPrincipleSectionsAndNoDecisionRule()
    {
        // Assert
        WorkerRole.Retrospective.Name.ShouldBe("retrospective");
        WorkerRole.Retrospective.Capability.ShouldBe(WorkerCapability.Restricted);
        WorkerRole.Retrospective.PrincipleSections.ShouldBe(PrincipleSectionSet.None);
        WorkerRole.Retrospective.CarriesDecisionRule.ShouldBeFalse();
    }

    [Fact]
    public void TheVettingRole_RunsRestrictedWithNoPrincipleSectionsAndNoDecisionRule()
    {
        // Assert
        WorkerRole.Vetting.Name.ShouldBe("vetting");
        WorkerRole.Vetting.Capability.ShouldBe(WorkerCapability.Restricted);
        WorkerRole.Vetting.PrincipleSections.ShouldBe(PrincipleSectionSet.None);
        WorkerRole.Vetting.CarriesDecisionRule.ShouldBeFalse();
    }

    [Theory]
    [InlineData("triage", RunSubjectKind.ClaimedIssue)]
    [InlineData("implement", RunSubjectKind.ClaimedIssue)]
    [InlineData("review", RunSubjectKind.ClaimedIssue)]
    [InlineData("postmortem", RunSubjectKind.FinishedIssue)]
    [InlineData("retrospective", RunSubjectKind.None)]
    [InlineData("vetting", RunSubjectKind.None)]
    public void EachRole_DeclaresItsRunSubjectKind(string roleName, RunSubjectKind expected)
    {
        // Assert
        WorkerRole.FromStored(roleName).SubjectKind.ShouldBe(expected);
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
