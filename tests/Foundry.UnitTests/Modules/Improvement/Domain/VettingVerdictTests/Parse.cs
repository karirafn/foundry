using Foundry.Modules.Improvement.Contracts.Events;
using Foundry.Modules.Improvement.Domain.Vetting;
using Foundry.Shared;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Improvement.Domain.VettingVerdictTests;

public sealed class Parse
{
    private static readonly SuggestionVettingRework Reworked = new(
        "Title",
        "Summary",
        "Change",
        ["Criterion"],
        SuggestionVettingTargets.Repository,
        ["e1", "e1"]);

    [Fact]
    public void WhenTheVerdictHolds_BuildsAHoldsVerdictWithTheTrimmedReason()
    {
        // Act
        Result<VettingVerdict> result = VettingVerdict.Parse(SuggestionVettingVerdicts.Holds, "  It holds. ", reworked: null);

        // Assert
        result.ShouldBeOfType<Result<VettingVerdict>.Success>().Value.ShouldBe(new VettingVerdict.Holds("It holds."));
    }

    [Fact]
    public void WhenTheVerdictDismisses_BuildsADismissedVerdict()
    {
        // Act
        Result<VettingVerdict> result = VettingVerdict.Parse(SuggestionVettingVerdicts.Dismiss, "False premise.", reworked: null);

        // Assert
        result.ShouldBeOfType<Result<VettingVerdict>.Success>().Value.ShouldBeOfType<VettingVerdict.Dismissed>();
    }

    [Fact]
    public void WhenTheVerdictIsRework_BuildsTheReworkWithItsTargetAndDistinctEvidence()
    {
        // Act
        Result<VettingVerdict> result = VettingVerdict.Parse(SuggestionVettingVerdicts.Rework, "Half holds.", Reworked);

        // Assert
        SuggestionRework rework = result.ShouldBeOfType<Result<VettingVerdict>.Success>().Value
            .ShouldBeOfType<VettingVerdict.Reworked>().Rework;
        rework.ShouldSatisfyAllConditions(
            () => rework.Title.Value.ShouldBe("Title"),
            () => rework.Target.ShouldBe(ReworkTarget.Repository),
            () => rework.Evidence.ShouldBe(["e1"]));
    }

    [Theory]
    [InlineData(SuggestionVettingVerdicts.Rework, false, "reworked")]
    [InlineData(SuggestionVettingVerdicts.Holds, true, "reworked")]
    [InlineData(SuggestionVettingVerdicts.Dismiss, true, "reworked")]
    [InlineData("premise_false", false, "verdict")]
    public void WhenTheReworkedTextDoesNotMatchTheVerdict_FailsNamingTheField(string verdict, bool withRework, string field)
    {
        // Act
        Result<VettingVerdict> result = VettingVerdict.Parse(verdict, "Reason.", withRework ? Reworked : null);

        // Assert
        Error error = result.ShouldBeOfType<Result<VettingVerdict>.Failure>().Error;
        error.Code.ShouldBe(VettingVerdict.InvalidCode);
        error.Message.ShouldBe(field);
    }

    [Fact]
    public void WhenTheReasonIsBlank_Fails()
    {
        // Act
        Result<VettingVerdict> result = VettingVerdict.Parse(SuggestionVettingVerdicts.Holds, " ", reworked: null);

        // Assert
        result.ShouldBeOfType<Result<VettingVerdict>.Failure>().Error.Message.ShouldBe("reason");
    }

    [Fact]
    public void WhenTheReworkTargetIsUnknown_Fails()
    {
        // Act
        Result<VettingVerdict> result = VettingVerdict.Parse(
            SuggestionVettingVerdicts.Rework,
            "Reason.",
            Reworked with { Target = "elsewhere" });

        // Assert
        result.ShouldBeOfType<Result<VettingVerdict>.Failure>().Error.Message.ShouldBe("reworked.target");
    }
}
