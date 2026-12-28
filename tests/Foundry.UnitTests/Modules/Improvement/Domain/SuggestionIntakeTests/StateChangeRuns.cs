using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.Intake;
using Foundry.Modules.Improvement.Domain.ValueObjects;

using Shouldly;

using Xunit;

using static Foundry.UnitTests.Modules.Improvement.Domain.IntakeBuilder;

namespace Foundry.UnitTests.Modules.Improvement.Domain.SuggestionIntakeTests;

/// <summary>Every state change a verdict causes records the run whose verdict caused it.</summary>
public sealed class StateChangeRuns
{
    private static readonly Guid VerdictRun = Guid.Parse("0196f0a2-0000-7000-8000-0000000000aa");
    private static readonly Guid CitedRun = Guid.NewGuid();
    private static readonly MetricEntry E1 = Entry("e1");
    private static readonly MetricEntry E2 = Entry("e2", [CitedRun]);

    [Fact]
    public void WhenAVerdictRaisesASuggestion_TheRaiseRecordsTheVerdictsRun()
    {
        // Act
        IntakeResult result = TakeIn(ImprovementRole.Postmortem, Proposing(Proposal()), [E1], workerRunId: VerdictRun);

        // Assert
        result.Raised.ShouldHaveSingleItem().StateHistory.ShouldHaveSingleItem().WorkerRunId.ShouldBe(VerdictRun);
    }

    [Fact]
    public void WhenAVerdictWithdrawsASuggestion_TheWithdrawalRecordsTheVerdictsRun()
    {
        // Arrange
        Suggestion suggestion = RaiseOpen(E1);

        // Act
        TakeIn(
            ImprovementRole.Retrospective,
            Withdrawing(new SuggestionWithdrawalRequest(suggestion.Id.Value, WithdrawalKind.Resolved, ["e1"], null)),
            [E1],
            stored: [suggestion],
            at: RaisedAt.AddDays(1),
            workerRunId: VerdictRun);

        // Assert
        SuggestionStateChange change = suggestion.StateHistory[^1];
        (change.To, change.WorkerRunId).ShouldBe((SuggestionState.Withdrawn, (Guid?)VerdictRun));
    }

    [Fact]
    public void WhenAVerdictMakesASuggestionStale_TheChangeRecordsThatVerdictsRun()
    {
        // Arrange
        Suggestion suggestion = RaiseOpen(E1);

        for (int verdict = 1; verdict < ImprovementThresholds.RetrospectivesUntilStale; verdict++)
        {
            TakeIn(ImprovementRole.Retrospective, Proposing(), [], stored: [suggestion], at: RaisedAt.AddDays(verdict));
        }

        // Act
        TakeIn(ImprovementRole.Retrospective, Proposing(), [], stored: [suggestion], at: RaisedAt.AddDays(30), workerRunId: VerdictRun);

        // Assert
        SuggestionStateChange change = suggestion.StateHistory[^1];
        (change.To, change.WorkerRunId).ShouldBe((SuggestionState.Stale, (Guid?)VerdictRun));
    }

    [Fact]
    public void WhenAVerdictReopensADismissedSuggestion_TheReopeningRecordsTheVerdictsRun()
    {
        // Arrange
        Suggestion suggestion = RaiseOpen(E1);
        suggestion.Dismiss(Text("Not now"), RaisedAt.AddDays(1));

        // Act
        TakeIn(
            ImprovementRole.Postmortem,
            Citing(new SuggestionCitation(suggestion.Id.Value, ["e2"], "It happened again.")),
            [E2],
            stored: [suggestion],
            runEndTimes: new Dictionary<Guid, DateTimeOffset> { [CitedRun] = RaisedAt.AddDays(2) },
            at: RaisedAt.AddDays(3),
            workerRunId: VerdictRun);

        // Assert
        SuggestionStateChange change = suggestion.StateHistory[^1];
        (change.To, change.WorkerRunId).ShouldBe((SuggestionState.Vetting, (Guid?)VerdictRun));
    }

    [Fact]
    public void WhenTheOperatorDismissesASuggestion_TheChangeRecordsNoRun()
    {
        // Arrange
        Suggestion suggestion = RaiseOpen(E1);

        // Act
        suggestion.Dismiss(Text("Not now"), RaisedAt.AddDays(1));

        // Assert
        suggestion.StateHistory[^1].WorkerRunId.ShouldBeNull();
    }
}
