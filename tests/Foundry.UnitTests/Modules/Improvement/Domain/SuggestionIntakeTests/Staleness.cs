using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.Intake;
using Foundry.Modules.Improvement.Domain.ValueObjects;

using Shouldly;

using Xunit;

using static Foundry.UnitTests.Modules.Improvement.Domain.IntakeBuilder;

namespace Foundry.UnitTests.Modules.Improvement.Domain.SuggestionIntakeTests;

public sealed class Staleness
{
    private static readonly DateTimeOffset FourthVerdictAt = RaisedAt.AddDays(28);
    private static readonly MetricEntry E1 = Entry("e1");

    private static void TakeInUncited(ImprovementRole role, Suggestion suggestion, int verdicts, DateTimeOffset? at = null)
    {
        for (int verdict = 0; verdict < verdicts; verdict++)
        {
            TakeIn(role, Proposing(), [], stored: [suggestion], at: at ?? RaisedAt.AddDays(7 * (verdict + 1)));
        }
    }

    [Fact]
    public void WhenFourRetrospectivesInARowDoNotCiteIt_MovesItToStaleOnTheFourth()
    {
        // Arrange
        Suggestion suggestion = RaiseOpen(E1);
        TakeInUncited(ImprovementRole.Retrospective, suggestion, 3);

        // Act
        TakeInUncited(ImprovementRole.Retrospective, suggestion, 1, FourthVerdictAt);

        // Assert
        SuggestionStateChange change = suggestion.StateHistory[^1];
        change.ShouldSatisfyAllConditions(
            () => suggestion.State.ShouldBe(SuggestionState.Stale),
            () => change.From.ShouldBe(SuggestionState.Open),
            () => change.ChangedAt.ShouldBe(FourthVerdictAt));
    }

    [Fact]
    public void WhenThreeRetrospectivesDoNotCiteIt_KeepsItOpen()
    {
        // Arrange
        Suggestion suggestion = RaiseOpen(E1);

        // Act
        TakeInUncited(ImprovementRole.Retrospective, suggestion, 3);

        // Assert
        suggestion.State.ShouldBe(SuggestionState.Open);
    }

    [Fact]
    public void WhenAnAcceptedCitationComesBetween_RestartsTheCount()
    {
        // Arrange
        Suggestion suggestion = RaiseOpen(E1);
        TakeInUncited(ImprovementRole.Retrospective, suggestion, 3);
        TakeIn(ImprovementRole.Postmortem, Citing(new SuggestionCitation(suggestion.Id.Value, ["e1"], null)), [E1], stored: [suggestion]);

        // Act
        TakeInUncited(ImprovementRole.Retrospective, suggestion, 3);

        // Assert
        suggestion.State.ShouldBe(SuggestionState.Open);
    }

    [Fact]
    public void WhenARetrospectiveCitesIt_DoesNotCountTowardsStale()
    {
        // Arrange
        Suggestion suggestion = RaiseOpen(E1);
        TakeInUncited(ImprovementRole.Retrospective, suggestion, 3);

        // Act
        TakeIn(ImprovementRole.Retrospective, Citing(new SuggestionCitation(suggestion.Id.Value, ["e1"], null)), [E1], stored: [suggestion]);

        // Assert
        suggestion.ShouldSatisfyAllConditions(
            () => suggestion.State.ShouldBe(SuggestionState.Open),
            () => suggestion.UncitedRetrospectiveVerdicts.ShouldBe(0));
    }

    [Fact]
    public void WhenPostmortemsDoNotCiteIt_DoesNotCountTowardsStale()
    {
        // Arrange
        Suggestion suggestion = RaiseOpen(E1);

        // Act
        TakeInUncited(ImprovementRole.Postmortem, suggestion, ImprovementThresholds.RetrospectivesUntilStale);

        // Assert
        suggestion.ShouldSatisfyAllConditions(
            () => suggestion.State.ShouldBe(SuggestionState.Open),
            () => suggestion.UncitedRetrospectiveVerdicts.ShouldBe(0));
    }
}
