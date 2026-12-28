using Foundry.Modules.Improvement.Contracts.Events;
using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.Intake;
using Foundry.Modules.Improvement.Domain.ValueObjects;

using Shouldly;

using Xunit;

using static Foundry.UnitTests.Modules.Improvement.Domain.IntakeBuilder;

namespace Foundry.UnitTests.Modules.Improvement.Domain.SuggestionIntakeTests;

public sealed class Citations
{
    private static readonly DateTimeOffset ClosedAt = RaisedAt.AddDays(2);
    private static readonly DateTimeOffset CitedAt = RaisedAt.AddDays(5);

    private static readonly Guid FirstRun = Guid.NewGuid();
    private static readonly Guid LaterRun = Guid.NewGuid();
    private static readonly MetricEntry First = Entry("e1", [FirstRun]);
    private static readonly MetricEntry Later = Entry("e2", [LaterRun]);

    private static IntakeResult Cite(
        Suggestion suggestion,
        string entryId,
        string? reason = null,
        Dictionary<Guid, DateTimeOffset>? endTimes = null,
        Guid? roleRun = null) =>
        TakeIn(
            ImprovementRole.Postmortem,
            Citing(new SuggestionCitation(suggestion.Id.Value, [entryId], reason)),
            [First, Later],
            stored: [suggestion],
            runEndTimes: endTimes,
            at: CitedAt,
            workerRunId: roleRun);

    private static Dictionary<Guid, DateTimeOffset> LaterRunEndedAt(DateTimeOffset endedAt) => new() { [LaterRun] = endedAt };

    [Fact]
    public void WhenAnOpenSuggestionIsCitedWithANewRun_CountsTheSighting()
    {
        // Arrange
        Suggestion suggestion = RaiseOpen(First);

        // Act
        Cite(suggestion, "e2");

        // Assert
        suggestion.SightingCount.ShouldBe(2);
    }

    [Fact]
    public void WhenASuggestionIntakeRaisedIntoVettingIsCited_RecordsASightingAndRaisesNothingNew()
    {
        // Arrange
        Suggestion suggestion = RaiseInVetting(First);

        // Act
        IntakeResult result = Cite(suggestion, "e2");

        // Assert
        suggestion.ShouldSatisfyAllConditions(
            () => result.Raised.ShouldBeEmpty(),
            () => suggestion.SightingCount.ShouldBe(2),
            () => suggestion.State.ShouldBe(SuggestionState.Vetting),
            () => suggestion.IntegrationEvents.ShouldBeEmpty());
    }

    [Fact]
    public void WhenAnOpenSuggestionIsCited_TheSightingRecordsTheCitingRoleRun()
    {
        // Arrange
        Suggestion suggestion = RaiseOpen(First);
        Guid roleRun = Guid.NewGuid();

        // Act
        Cite(suggestion, "e2", roleRun: roleRun);

        // Assert
        suggestion.Sightings[^1].WorkerRunId.ShouldBe(roleRun);
    }

    [Fact]
    public void WhenADismissedSuggestionIsReopened_TheSightingRecordsTheCitingRoleRun()
    {
        // Arrange
        Suggestion suggestion = RaiseOpen(First);
        suggestion.Dismiss(Text("Not worth it"), ClosedAt);
        Guid roleRun = Guid.NewGuid();

        // Act
        Cite(suggestion, "e2", "The failures doubled since.", LaterRunEndedAt(ClosedAt.AddHours(1)), roleRun);

        // Assert
        suggestion.Sightings[^1].WorkerRunId.ShouldBe(roleRun);
    }

    [Fact]
    public void WhenAnOpenSuggestionIsCitedWithOnlyEarlierRuns_RecordsTheCitationWithoutCounting()
    {
        // Arrange
        Suggestion suggestion = RaiseOpen(First);

        // Act
        Cite(suggestion, "e1");

        // Assert
        suggestion.ShouldSatisfyAllConditions(
            () => suggestion.Sightings.Count.ShouldBe(2),
            () => suggestion.SightingCount.ShouldBe(1));
    }

    [Fact]
    public void WhenACitationNamesASuggestionTheRoleWasNotGiven_RejectsIt()
    {
        // Arrange
        Guid unknown = Guid.NewGuid();

        // Act
        IntakeResult result = TakeIn(
            ImprovementRole.Postmortem,
            Citing(new SuggestionCitation(unknown, ["e1"], null)),
            [First]);

        // Assert
        result.Drops.ShouldHaveSingleItem().ShouldBe(
            new IntakeDrop(IntakeDropReason.UnknownSuggestionId, $"citation of {unknown}", unknown.ToString()));
    }

    [Fact]
    public void WhenACitationNamesAnEntryNotSupplied_DropsIt()
    {
        // Arrange
        Suggestion suggestion = RaiseOpen(First);

        // Act
        IntakeResult result = Cite(suggestion, "e9");

        // Assert
        result.Drops.ShouldHaveSingleItem().Reason.ShouldBe(IntakeDropReason.UnknownEntry);
        suggestion.Sightings.Count.ShouldBe(1);
    }

    [Fact]
    public void WhenADismissedSuggestionIsCitedWithRunsEndedAfterTheDismissalAndAReason_ReopensItIntoVettingAsReRaised()
    {
        // Arrange
        Suggestion suggestion = RaiseOpen(First);
        suggestion.Dismiss(Text("Not worth it"), ClosedAt);

        // Act
        IntakeResult result = Cite(suggestion, "e2", "The failures doubled since.", LaterRunEndedAt(ClosedAt.AddHours(1)));

        // Assert
        suggestion.ShouldSatisfyAllConditions(
            () => result.Drops.ShouldBeEmpty(),
            () => suggestion.State.ShouldBe(SuggestionState.Vetting),
            () => suggestion.ReRaised.ShouldBeTrue(),
            () => suggestion.SightingCount.ShouldBe(2),
            () => suggestion.Sightings[^1].ReRaiseReason.ShouldBe("The failures doubled since."));
    }

    [Fact]
    public void WhenADismissedSuggestionIsReopened_TheStateHistoryRecordsTheReason()
    {
        // Arrange
        Suggestion suggestion = RaiseOpen(First);
        suggestion.Dismiss(Text("Not worth it"), ClosedAt);

        // Act
        Cite(suggestion, "e2", "The failures doubled since.", LaterRunEndedAt(ClosedAt.AddHours(1)));

        // Assert
        SuggestionStateChange change = suggestion.StateHistory[^1];
        change.ShouldSatisfyAllConditions(
            () => change.From.ShouldBe(SuggestionState.Dismissed),
            () => change.To.ShouldBe(SuggestionState.Vetting),
            () => change.ChangedAt.ShouldBe(CitedAt),
            () => change.Reason.ShouldBe("re-raised: The failures doubled since."));
    }

    [Fact]
    public void WhenADismissedSuggestionIsReopened_RequestsVettingWithoutAddingAVersion()
    {
        // Arrange
        Suggestion suggestion = RaiseOpen(First);
        suggestion.Dismiss(Text("Not worth it"), ClosedAt);
        suggestion.ClearIntegrationEvents();

        // Act
        Cite(suggestion, "e2", "The failures doubled since.", LaterRunEndedAt(ClosedAt.AddHours(1)));

        // Assert
        SuggestionVettingRequested request = suggestion.IntegrationEvents.OfType<SuggestionVettingRequested>().ShouldHaveSingleItem();
        request.ShouldSatisfyAllConditions(
            () => request.SuggestionId.ShouldBe(suggestion.Id.Value),
            () => request.VettingId.ShouldBe(suggestion.CurrentVettingId.ShouldNotBeNull()),
            () => request.Round.ShouldBe(0),
            () => suggestion.Versions.ShouldHaveSingleItem());
    }

    [Fact]
    public void WhenADismissedSuggestionIsCitedWithARunEndedBeforeTheDismissal_DropsTheCitation()
    {
        // Arrange
        Suggestion suggestion = RaiseOpen(First);
        suggestion.Dismiss(Text("Not worth it"), ClosedAt);

        // Act
        IntakeResult result = Cite(suggestion, "e2", "Still failing.", LaterRunEndedAt(ClosedAt.AddHours(-1)));

        // Assert
        result.Drops.ShouldHaveSingleItem().ShouldBe(
            new IntakeDrop(IntakeDropReason.EvidenceNotNewer, $"citation of {suggestion.Id.Value}", "dismissed"));
        suggestion.State.ShouldBe(SuggestionState.Dismissed);
    }

    [Fact]
    public void WhenADismissedSuggestionIsCitedWithARunThatHasNotEnded_DropsTheCitation()
    {
        // Arrange
        Suggestion suggestion = RaiseOpen(First);
        suggestion.Dismiss(Text("Not worth it"), ClosedAt);

        // Act
        IntakeResult result = Cite(suggestion, "e2", "Still failing.");

        // Assert
        result.Drops.ShouldHaveSingleItem().Reason.ShouldBe(IntakeDropReason.EvidenceNotNewer);
    }

    [Fact]
    public void WhenADismissedSuggestionIsCitedWithOnlyEarlierRuns_DropsTheCitation()
    {
        // Arrange
        Suggestion suggestion = RaiseOpen(First);
        suggestion.Dismiss(Text("Not worth it"), ClosedAt);

        // Act
        IntakeResult result = Cite(suggestion, "e1", "Still failing.", new() { [FirstRun] = CitedAt });

        // Assert
        result.Drops.ShouldHaveSingleItem().Reason.ShouldBe(IntakeDropReason.EvidenceNotNewer);
    }

    [Fact]
    public void WhenADismissedSuggestionIsCitedWithoutAReason_DropsTheCitation()
    {
        // Arrange
        Suggestion suggestion = RaiseOpen(First);
        suggestion.Dismiss(Text("Not worth it"), ClosedAt);

        // Act
        IntakeResult result = Cite(suggestion, "e2", " ", LaterRunEndedAt(ClosedAt.AddHours(1)));

        // Assert
        result.Drops.ShouldHaveSingleItem().Reason.ShouldBe(IntakeDropReason.ReRaiseReasonMissing);
        suggestion.State.ShouldBe(SuggestionState.Dismissed);
    }

    [Fact]
    public void WhenAClosedUnmergedSuggestionIsCitedWithNewerRunsAndAReason_ReopensItLikeADismissal()
    {
        // Arrange
        Suggestion suggestion = RaiseOpen(First);
        suggestion.MarkIssueCreated(7, "https://github.com/owner/repo/issues/7", triggerLabelApplied: true, RaisedAt.AddDays(1));
        suggestion.CloseUnmerged(ClosedAt);

        // Act
        Cite(suggestion, "e2", "The cause came back.", LaterRunEndedAt(ClosedAt.AddHours(1)));

        // Assert
        suggestion.State.ShouldBe(SuggestionState.Vetting);
    }

    [Fact]
    public void WhenAMergedSuggestionIsCitedWithANewRunAndNoReason_RecordsTheSightingAndStaysMerged()
    {
        // Arrange
        Suggestion suggestion = RaiseOpen(First);
        suggestion.MarkIssueCreated(7, "https://github.com/owner/repo/issues/7", triggerLabelApplied: true, RaisedAt.AddDays(1));
        suggestion.MarkMerged(ClosedAt, null).ShouldBeTrue();

        // Act
        Cite(suggestion, "e2");

        // Assert
        suggestion.ShouldSatisfyAllConditions(
            () => suggestion.SightingCount.ShouldBe(2),
            () => suggestion.State.ShouldBe(SuggestionState.Merged));
    }

    [Fact]
    public void WhenAWithdrawnSuggestionIsCitedWithARunEndedBeforeTheWithdrawal_DropsTheCitation()
    {
        // Arrange
        Suggestion suggestion = RaiseOpen(First);
        TakeIn(
            ImprovementRole.Retrospective,
            Withdrawing(new SuggestionWithdrawalRequest(suggestion.Id.Value, WithdrawalKind.Resolved, ["e1"], null)),
            [First],
            stored: [suggestion],
            at: ClosedAt);

        // Act
        IntakeResult result = Cite(suggestion, "e2", "It regressed.", LaterRunEndedAt(ClosedAt.AddHours(-1)));

        // Assert
        result.Drops.ShouldHaveSingleItem().ShouldBe(
            new IntakeDrop(IntakeDropReason.EvidenceNotNewer, $"citation of {suggestion.Id.Value}", "withdrawn"));
    }

    [Fact]
    public void WhenAWithdrawnSuggestionIsCitedWithARunEndedAfterTheWithdrawal_ReopensIt()
    {
        // Arrange
        Suggestion suggestion = RaiseOpen(First);
        TakeIn(
            ImprovementRole.Retrospective,
            Withdrawing(new SuggestionWithdrawalRequest(suggestion.Id.Value, WithdrawalKind.Resolved, ["e1"], null)),
            [First],
            stored: [suggestion],
            at: ClosedAt);

        // Act
        Cite(suggestion, "e2", "It regressed.", LaterRunEndedAt(ClosedAt.AddHours(1)));

        // Assert
        suggestion.State.ShouldBe(SuggestionState.Vetting);
    }

    [Fact]
    public void WhenAStaleSuggestionIsCitedWithARunEndedAfterItWentStale_ReopensIt()
    {
        // Arrange
        Suggestion suggestion = RaiseOpen(First);
        for (int verdict = 1; verdict <= ImprovementThresholds.RetrospectivesUntilStale; verdict++)
        {
            TakeIn(ImprovementRole.Retrospective, Proposing(), [], stored: [suggestion], at: ClosedAt);
        }

        // Act
        Cite(suggestion, "e2", "It shows up again.", LaterRunEndedAt(ClosedAt.AddHours(1)));

        // Assert
        suggestion.State.ShouldBe(SuggestionState.Vetting);
    }

    [Fact]
    public void WhenASuggestionWithAnIssueIsCitedWithANewRun_CountsTheSightingAndKeepsTheState()
    {
        // Arrange
        Suggestion suggestion = RaiseOpen(First);
        suggestion.MarkIssueCreated(7, "https://github.com/owner/repo/issues/7", triggerLabelApplied: true, ClosedAt);

        // Act
        Cite(suggestion, "e2");

        // Assert
        suggestion.ShouldSatisfyAllConditions(
            () => suggestion.State.ShouldBe(SuggestionState.IssueCreated),
            () => suggestion.SightingCount.ShouldBe(2));
    }
}
