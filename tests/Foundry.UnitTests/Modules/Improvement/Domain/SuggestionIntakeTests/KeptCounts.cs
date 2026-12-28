using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.Intake;
using Foundry.Modules.Improvement.Domain.ValueObjects;

using Shouldly;

using Xunit;

using static Foundry.UnitTests.Modules.Improvement.Domain.IntakeBuilder;

namespace Foundry.UnitTests.Modules.Improvement.Domain.SuggestionIntakeTests;

public sealed class KeptCounts
{
    private static readonly DateTimeOffset At = RaisedAt.AddDays(3);

    [Fact]
    public void WhenCitationsAreKeptAndDropped_CountsOnlyTheKeptOnes()
    {
        // Arrange
        MetricEntry entry = Entry("e1", [Guid.NewGuid()]);
        Suggestion first = RaiseOpen(entry);
        Suggestion second = RaiseOpen(entry);
        ImprovementVerdict verdict = Citing(
            new SuggestionCitation(first.Id.Value, ["e1"], null),
            new SuggestionCitation(second.Id.Value, ["e1"], null),
            new SuggestionCitation(Guid.NewGuid(), ["e1"], null));

        // Act
        IntakeResult result = TakeIn(ImprovementRole.Retrospective, verdict, [entry], stored: [first, second], at: At);

        // Assert
        result.ShouldSatisfyAllConditions(
            () => result.CitationsKept.ShouldBe(2),
            () => result.Drops.ShouldHaveSingleItem().Reason.ShouldBe(IntakeDropReason.UnknownSuggestionId));
    }

    [Fact]
    public void WhenWithdrawalsAreKeptAndDropped_CountsOnlyTheKeptOnes()
    {
        // Arrange
        MetricEntry entry = Entry("e1");
        Suggestion open = RaiseOpen(entry);
        Suggestion dismissed = RaiseOpen(entry);
        dismissed.Dismiss(Text("Not now"), RaisedAt.AddDays(1)).ShouldBeTrue();
        ImprovementVerdict verdict = Withdrawing(
            new SuggestionWithdrawalRequest(open.Id.Value, WithdrawalKind.Resolved, ["e1"], null),
            new SuggestionWithdrawalRequest(dismissed.Id.Value, WithdrawalKind.Resolved, ["e1"], null));

        // Act
        IntakeResult result = TakeIn(ImprovementRole.Retrospective, verdict, [entry], stored: [open, dismissed], at: At);

        // Assert
        result.ShouldSatisfyAllConditions(
            () => result.WithdrawalsKept.ShouldBe(1),
            () => result.Drops.ShouldHaveSingleItem().Reason.ShouldBe(IntakeDropReason.WithdrawalRejected));
    }
}
