using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Workers.Contracts;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Domain.ValueObjects.TriageVerdictTests;

public sealed class Ready
{
    private static readonly DateTimeOffset DecidedAt = new(2026, 11, 26, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void WhenNoDemandIsGiven_ItIsDemandingWithNoReason()
    {
        // Act
        TriageVerdict.Ready verdict = new(IssueKind.Feature, DecidedAt);

        // Assert
        verdict.ShouldSatisfyAllConditions(
            () => verdict.Demand.ShouldBe(ImplementDemand.Demanding),
            () => verdict.DemandReason.ShouldBeNull());
    }

    [Fact]
    public void WhenARoutineDemandIsGiven_ItCarriesTheDemandAndReason()
    {
        // Act
        TriageVerdict.Ready verdict = new(IssueKind.Feature, DecidedAt, ImplementDemand.Routine, "none");

        // Assert
        verdict.ShouldSatisfyAllConditions(
            () => verdict.Demand.ShouldBe(ImplementDemand.Routine),
            () => verdict.DemandReason.ShouldBe("none"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void WhenTheReasonIsBlank_ItStoresNoReason(string reason)
    {
        // Act
        TriageVerdict.Ready verdict = new(IssueKind.Feature, DecidedAt, ImplementDemand.Routine, reason);

        // Assert
        verdict.DemandReason.ShouldBeNull();
    }

    [Fact]
    public void WhenTheReasonIsExactlyAtTheCap_ItIsKept()
    {
        // Arrange
        string reason = new('a', TriageVerdict.Ready.DemandReasonMaxLength);

        // Act
        TriageVerdict.Ready verdict = new(IssueKind.Feature, DecidedAt, ImplementDemand.Routine, reason);

        // Assert
        verdict.DemandReason.ShouldBe(reason);
    }

    [Fact]
    public void WhenTheReasonIsOverTheCap_Throws()
    {
        // Arrange
        string reason = new('a', TriageVerdict.Ready.DemandReasonMaxLength + 1);

        // Act
        ArgumentException exception = Should.Throw<ArgumentException>(
            () => new TriageVerdict.Ready(IssueKind.Feature, DecidedAt, ImplementDemand.Routine, reason));

        // Assert
        exception.ParamName.ShouldBe("demandReason");
    }

    [Fact]
    public void WhenNoScreenshotsAreGiven_ItOwesNoneWithNoReason()
    {
        // Act
        TriageVerdict.Ready verdict = new(IssueKind.Feature, DecidedAt, ImplementDemand.Routine, "none");

        // Assert
        verdict.ShouldSatisfyAllConditions(
            () => verdict.Screenshots.ShouldBe(ScreenshotRequirement.None),
            () => verdict.ScreenshotsReason.ShouldBeNull());
    }

    [Fact]
    public void WhenScreenshotsAreRequired_ItCarriesTheRequirementAndReason()
    {
        // Act
        TriageVerdict.Ready verdict = new(
            IssueKind.Feature, DecidedAt, ImplementDemand.Routine, "none", ScreenshotRequirement.Required, "Adds a dialog.");

        // Assert
        verdict.ShouldSatisfyAllConditions(
            () => verdict.Screenshots.ShouldBe(ScreenshotRequirement.Required),
            () => verdict.ScreenshotsReason.ShouldBe("Adds a dialog."));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void WhenTheScreenshotsReasonIsBlank_ItStoresNoReason(string reason)
    {
        // Act
        TriageVerdict.Ready verdict = new(
            IssueKind.Feature, DecidedAt, ImplementDemand.Routine, "none", ScreenshotRequirement.Required, reason);

        // Assert
        verdict.ScreenshotsReason.ShouldBeNull();
    }

    [Fact]
    public void WhenTheScreenshotsReasonIsExactlyAtTheCap_ItIsKept()
    {
        // Arrange
        string reason = new('a', TriageVerdict.Ready.ScreenshotsReasonMaxLength);

        // Act
        TriageVerdict.Ready verdict = new(
            IssueKind.Feature, DecidedAt, ImplementDemand.Routine, "none", ScreenshotRequirement.Required, reason);

        // Assert
        verdict.ScreenshotsReason.ShouldBe(reason);
    }

    [Fact]
    public void WhenTheScreenshotsReasonIsOverTheCap_Throws()
    {
        // Arrange
        string reason = new('a', TriageVerdict.Ready.ScreenshotsReasonMaxLength + 1);

        // Act
        ArgumentException exception = Should.Throw<ArgumentException>(
            () => new TriageVerdict.Ready(
                IssueKind.Feature, DecidedAt, ImplementDemand.Routine, "none", ScreenshotRequirement.Required, reason));

        // Assert
        exception.ParamName.ShouldBe("screenshotsReason");
    }

    [Fact]
    public void WhenTheScreenshotsValueIsUndefined_Throws()
    {
        // Act
        ArgumentOutOfRangeException exception = Should.Throw<ArgumentOutOfRangeException>(
            () => new TriageVerdict.Ready(IssueKind.Feature, DecidedAt, ImplementDemand.Routine, "none", (ScreenshotRequirement)7));

        // Assert
        exception.ParamName.ShouldBe("screenshots");
    }

    [Fact]
    public void WhenTwoVerdictsDifferOnlyInScreenshots_TheyAreNotEqual()
    {
        // Arrange
        TriageVerdict.Ready none = new(IssueKind.Feature, DecidedAt, ImplementDemand.Routine, "none", ScreenshotRequirement.None);

        // Act
        bool equal = none == new TriageVerdict.Ready(
            IssueKind.Feature, DecidedAt, ImplementDemand.Routine, "none", ScreenshotRequirement.Required);

        // Assert
        equal.ShouldBeFalse();
    }

    [Fact]
    public void WhenTwoVerdictsDifferOnlyInDemand_TheyAreNotEqual()
    {
        // Arrange
        TriageVerdict.Ready routine = new(IssueKind.Feature, DecidedAt, ImplementDemand.Routine);

        // Act
        bool equal = routine == new TriageVerdict.Ready(IssueKind.Feature, DecidedAt, ImplementDemand.Demanding);

        // Assert
        equal.ShouldBeFalse();
    }
}
