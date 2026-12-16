using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.Measurements;
using Foundry.Modules.Improvement.Domain.ValueObjects;

using Shouldly;

using Xunit;

using static Foundry.UnitTests.Modules.Improvement.Domain.IntakeBuilder;

namespace Foundry.UnitTests.Modules.Improvement.Domain.SuggestionTests;

public sealed class StateTransitions
{
    private static readonly DateTimeOffset ChangedAt = RaisedAt.AddDays(1);

    [Fact]
    public void WhenAnOpenSuggestionIsDismissed_RecordsThePreviousStateTheNewStateTheTimeAndTheReason()
    {
        // Arrange
        Suggestion suggestion = RaiseOpen(Entry("e1"));

        // Act
        bool dismissed = suggestion.Dismiss(Text("Already planned"), ChangedAt);

        // Assert
        SuggestionStateChange change = suggestion.StateHistory[^1];
        change.ShouldSatisfyAllConditions(
            () => dismissed.ShouldBeTrue(),
            () => suggestion.State.ShouldBe(SuggestionState.Dismissed),
            () => suggestion.StateChangedAt.ShouldBe(ChangedAt),
            () => change.From.ShouldBe(SuggestionState.Open),
            () => change.To.ShouldBe(SuggestionState.Dismissed),
            () => change.ChangedAt.ShouldBe(ChangedAt),
            () => change.Reason.ShouldBe("Already planned"));
    }

    [Fact]
    public void WhenAFiledIssueIsClosedUnmerged_RecordsTheReasonIssueClosed()
    {
        // Arrange
        Suggestion suggestion = RaiseOpen(Entry("e1"));
        suggestion.MarkIssueCreated(7, "https://github.com/owner/repo/issues/7", triggerLabelApplied: true, ChangedAt);

        // Act
        suggestion.CloseUnmerged(ChangedAt.AddDays(1));

        // Assert
        suggestion.State.ShouldBe(SuggestionState.ClosedUnmerged);
        suggestion.StateHistory[^1].Reason.ShouldBe("issue closed");
    }

    [Fact]
    public void WhenAMergedSuggestionIsMeasured_MovesToMeasured()
    {
        // Arrange
        Suggestion suggestion = RaiseOpen(Entry("e1"));
        suggestion.MarkIssueCreated(7, "https://github.com/owner/repo/issues/7", triggerLabelApplied: true, ChangedAt);
        suggestion.MarkMerged(ChangedAt.AddDays(1), pullRequestUrl: null);

        // Act
        bool measured = suggestion.MarkMeasured(Measurement.WithoutWindow, ChangedAt.AddDays(2));

        // Assert
        measured.ShouldBeTrue();
        suggestion.State.ShouldBe(SuggestionState.Measured);
    }

    [Fact]
    public void WhenATransitionDoesNotStartFromItsState_ChangesNothing()
    {
        // Arrange
        Suggestion suggestion = RaiseOpen(Entry("e1"));
        int changesBefore = suggestion.StateHistory.Count;

        // Act
        bool merged = suggestion.MarkMerged(ChangedAt, pullRequestUrl: null);

        // Assert
        suggestion.ShouldSatisfyAllConditions(
            () => merged.ShouldBeFalse(),
            () => suggestion.State.ShouldBe(SuggestionState.Open),
            () => suggestion.StateHistory.Count.ShouldBe(changesBefore));
    }
}
