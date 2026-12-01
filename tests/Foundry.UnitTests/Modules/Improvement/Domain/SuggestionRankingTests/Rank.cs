using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.Intake;
using Foundry.Modules.Improvement.Domain.ValueObjects;

using Shouldly;

using Xunit;

using static Foundry.UnitTests.Modules.Improvement.Domain.IntakeBuilder;

namespace Foundry.UnitTests.Modules.Improvement.Domain.SuggestionRankingTests;

public sealed class Rank
{
    private static Suggestion RaiseWith(string title, int benefit = 4, string effort = "S", int days = 0)
    {
        MetricEntry entry = Entry("e1", [Guid.NewGuid()]);
        IntakeResult result = TakeIn(
            ImprovementRole.Postmortem,
            Proposing(Proposal(benefit, ["e1"], title: title) with { Effort = effort }),
            [entry],
            at: RaisedAt.AddDays(days));
        return result.Raised.ShouldHaveSingleItem();
    }

    private static void SightAgain(Suggestion suggestion)
    {
        MetricEntry entry = Entry("e2", [Guid.NewGuid()]);
        TakeIn(ImprovementRole.Postmortem, Citing(new SuggestionCitation(suggestion.Id.Value, ["e2"], null)), [entry], stored: [suggestion]);
    }

    private static IEnumerable<string> RankTitles(params Suggestion[] suggestions) =>
        SuggestionRanking.Rank(suggestions).Select(s => s.Title.Value);

    [Fact]
    public void OrdersByBenefitHighestFirst()
    {
        // Act & Assert
        RankTitles(RaiseWith("low", benefit: 3), RaiseWith("high", benefit: 5)).ShouldBe(["high", "low"]);
    }

    [Fact]
    public void WhenBenefitTies_OrdersByMostSightingsFirst()
    {
        // Arrange
        Suggestion once = RaiseWith("once");
        Suggestion twice = RaiseWith("twice");
        SightAgain(twice);

        // Act & Assert
        RankTitles(once, twice).ShouldBe(["twice", "once"]);
    }

    [Fact]
    public void WhenBenefitAndSightingsTie_OrdersBySmallestEffortFirst()
    {
        // Act & Assert
        RankTitles(RaiseWith("large", effort: "L"), RaiseWith("small", effort: "S"), RaiseWith("medium", effort: "M"))
            .ShouldBe(["small", "medium", "large"]);
    }

    [Fact]
    public void WhenEverythingElseTies_OrdersOldestFirst()
    {
        // Act & Assert
        RankTitles(RaiseWith("newer", days: 2), RaiseWith("older", days: 1)).ShouldBe(["older", "newer"]);
    }
}
