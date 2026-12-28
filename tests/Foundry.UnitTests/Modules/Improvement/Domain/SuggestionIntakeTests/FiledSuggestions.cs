using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.Intake;
using Foundry.Modules.Improvement.Domain.ValueObjects;

using Shouldly;

using Xunit;

using static Foundry.UnitTests.Modules.Improvement.Domain.IntakeBuilder;

namespace Foundry.UnitTests.Modules.Improvement.Domain.SuggestionIntakeTests;

public sealed class FiledSuggestions
{
    private static readonly MetricEntry E1 = Entry("e1", [Guid.NewGuid()]);

    private static Suggestion Filed()
    {
        Suggestion suggestion = RaiseOpen(E1);
        suggestion.MarkIssueCreated(7, "https://github.com/owner/repo/issues/7", triggerLabelApplied: true, RaisedAt.AddDays(1)).ShouldBeTrue();
        return suggestion;
    }

    [Fact]
    public void WhenARetrospectiveCitesAFiledSuggestion_RecordsASightingAndKeepsItsState()
    {
        // Arrange
        Suggestion filed = Filed();
        int sightings = filed.Sightings.Count;

        // Act
        IntakeResult result = TakeIn(
            ImprovementRole.Retrospective,
            Citing(new SuggestionCitation(filed.Id.Value, ["e1"], null)),
            [E1],
            stored: [filed],
            at: RaisedAt.AddDays(2));

        // Assert
        result.ShouldSatisfyAllConditions(
            () => filed.State.ShouldBe(SuggestionState.IssueCreated),
            () => filed.Sightings.Count.ShouldBe(sightings + 1),
            () => result.Drops.ShouldBeEmpty());
    }

    [Fact]
    public void WhenARetrospectiveSupersedesAnOpenSuggestionByAFiledOne_WithdrawsTheOpenOne()
    {
        // Arrange
        Suggestion open = RaiseOpen(E1);
        Suggestion filed = Filed();

        // Act
        TakeIn(
            ImprovementRole.Retrospective,
            Withdrawing(new SuggestionWithdrawalRequest(open.Id.Value, WithdrawalKind.Superseded, [], filed.Id.Value)),
            [E1],
            stored: [open, filed],
            at: RaisedAt.AddDays(2));

        // Assert
        open.ShouldSatisfyAllConditions(
            () => open.State.ShouldBe(SuggestionState.Withdrawn),
            () => filed.State.ShouldBe(SuggestionState.IssueCreated));
    }
}
