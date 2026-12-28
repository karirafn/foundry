using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.Filing;
using Foundry.Modules.Improvement.Domain.Intake;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Shared;

using Shouldly;

using Xunit;

using static Foundry.UnitTests.Modules.Improvement.Domain.IntakeBuilder;

namespace Foundry.UnitTests.Modules.Improvement.Domain.SuggestionIntakeTests;

public sealed class Withdrawals
{
    private static readonly DateTimeOffset WithdrawnAt = RaisedAt.AddDays(3);
    private static readonly MetricEntry E1 = Entry("e1");

    private static IntakeResult Withdraw(
        ImprovementRole role,
        SuggestionWithdrawalRequest request,
        params Suggestion[] stored) =>
        TakeIn(role, Withdrawing(request), [E1], stored: stored, at: WithdrawnAt);

    private static SuggestionWithdrawalRequest Resolved(Suggestion suggestion, params string[] entryIds) =>
        new(suggestion.Id.Value, WithdrawalKind.Resolved, entryIds, null);

    private static SuggestionWithdrawalRequest Implemented(Suggestion suggestion, string? note) =>
        new(suggestion.Id.Value, WithdrawalKind.Implemented, [], null, note);

    [Fact]
    public void WhenARetrospectiveWithdrawsAnOpenSuggestionAsResolved_MovesItToWithdrawnWithThatReason()
    {
        // Arrange
        Suggestion suggestion = RaiseOpen(E1);

        // Act
        IntakeResult result = Withdraw(ImprovementRole.Retrospective, Resolved(suggestion, "e1"), suggestion);

        // Assert
        SuggestionStateChange change = suggestion.StateHistory[^1];
        change.ShouldSatisfyAllConditions(
            () => result.Drops.ShouldBeEmpty(),
            () => suggestion.State.ShouldBe(SuggestionState.Withdrawn),
            () => change.From.ShouldBe(SuggestionState.Open),
            () => change.To.ShouldBe(SuggestionState.Withdrawn),
            () => change.ChangedAt.ShouldBe(WithdrawnAt),
            () => change.Reason.ShouldBe("resolved: e1"));
    }

    [Fact]
    public void WhenARetrospectiveWithdrawsAnOpenSuggestionAsSuperseded_RecordsTheSupersedingSuggestion()
    {
        // Arrange
        Suggestion suggestion = RaiseOpen(E1);
        Suggestion successor = RaiseOpen(E1);

        // Act
        Withdraw(
            ImprovementRole.Retrospective,
            new SuggestionWithdrawalRequest(suggestion.Id.Value, WithdrawalKind.Superseded, [], successor.Id.Value),
            suggestion,
            successor);

        // Assert
        suggestion.State.ShouldBe(SuggestionState.Withdrawn);
        suggestion.StateHistory[^1].Reason.ShouldBe($"superseded by {successor.Id.Value}");
    }

    [Fact]
    public void WhenAResolvedWithdrawalCitesNoEntry_RejectsIt()
    {
        // Arrange
        Suggestion suggestion = RaiseOpen(E1);

        // Act
        IntakeResult result = Withdraw(ImprovementRole.Retrospective, Resolved(suggestion), suggestion);

        // Assert
        result.Drops.ShouldHaveSingleItem().ShouldBe(
            new IntakeDrop(IntakeDropReason.SchemaInvalid, $"withdrawal of {suggestion.Id.Value}", "entry_ids"));
        suggestion.State.ShouldBe(SuggestionState.Open);
    }

    [Fact]
    public void WhenASupersededWithdrawalNamesAnUnknownSuggestion_RejectsIt()
    {
        // Arrange
        Suggestion suggestion = RaiseOpen(E1);

        // Act
        IntakeResult result = Withdraw(
            ImprovementRole.Retrospective,
            new SuggestionWithdrawalRequest(suggestion.Id.Value, WithdrawalKind.Superseded, [], Guid.NewGuid()),
            suggestion);

        // Assert
        result.Drops.ShouldHaveSingleItem().Reason.ShouldBe(IntakeDropReason.UnknownSuggestionId);
        suggestion.State.ShouldBe(SuggestionState.Open);
    }

    [Fact]
    public void WhenTheSuggestionIsDismissed_RejectsTheWithdrawal()
    {
        // Arrange
        Suggestion suggestion = RaiseOpen(E1);
        suggestion.Dismiss(Text("Not now"), RaisedAt.AddDays(1));

        // Act
        IntakeResult result = Withdraw(ImprovementRole.Retrospective, Resolved(suggestion, "e1"), suggestion);

        // Assert
        result.Drops.ShouldHaveSingleItem().ShouldBe(
            new IntakeDrop(IntakeDropReason.WithdrawalRejected, $"withdrawal of {suggestion.Id.Value}", "dismissed"));
        suggestion.State.ShouldBe(SuggestionState.Dismissed);
    }

    [Fact]
    public void WhenTheSuggestionHasAnIssue_RejectsTheWithdrawal()
    {
        // Arrange
        Suggestion suggestion = RaiseOpen(E1);
        suggestion.MarkIssueCreated(7, "https://github.com/owner/repo/issues/7", triggerLabelApplied: true, RaisedAt.AddDays(1));

        // Act
        IntakeResult result = Withdraw(ImprovementRole.Retrospective, Resolved(suggestion, "e1"), suggestion);

        // Assert
        result.Drops.ShouldHaveSingleItem().Reason.ShouldBe(IntakeDropReason.WithdrawalRejected);
        suggestion.State.ShouldBe(SuggestionState.IssueCreated);
    }

    [Fact]
    public void WhenAPostmortemWithdraws_RejectsIt()
    {
        // Arrange
        Suggestion suggestion = RaiseOpen(E1);

        // Act
        IntakeResult result = Withdraw(ImprovementRole.Postmortem, Resolved(suggestion, "e1"), suggestion);

        // Assert
        result.Drops.ShouldHaveSingleItem().ShouldBe(
            new IntakeDrop(IntakeDropReason.WithdrawalRejected, $"withdrawal of {suggestion.Id.Value}", "postmortem"));
        suggestion.State.ShouldBe(SuggestionState.Open);
    }

    [Fact]
    public void WhenAFilingRequestIsPending_RejectsTheWithdrawalNamingTheFilingStateAndTakesInTheOthers()
    {
        // Arrange
        Suggestion pending = RaiseOpen(E1);
        Suggestion other = RaiseOpen(E1);
        IssueText issueText = IssueText.Create("Name the test command", "Body").ShouldBeOfType<Result<IssueText>.Success>().Value;
        pending.RequestIssue(issueText, MonitoredRepositoryId.New(), WithdrawnAt.AddMinutes(-1));

        // Act
        IntakeResult result = TakeIn(
            ImprovementRole.Retrospective,
            Withdrawing(Resolved(pending, "e1"), Resolved(other, "e1")),
            [E1],
            stored: [pending, other],
            at: WithdrawnAt);

        // Assert
        result.ShouldSatisfyAllConditions(
            () => result.Drops.ShouldHaveSingleItem().ShouldBe(
                new IntakeDrop(IntakeDropReason.WithdrawalRejected, $"withdrawal of {pending.Id.Value}", "filing_requested")),
            () => pending.State.ShouldBe(SuggestionState.Open),
            () => other.State.ShouldBe(SuggestionState.Withdrawn));
    }

    [Fact]
    public void WhenARetrospectiveWithdrawsAnOpenSuggestionAsImplemented_MovesItToWithdrawnWithTheNoteAsReason()
    {
        // Arrange
        Suggestion suggestion = RaiseOpen(E1);

        // Act
        IntakeResult result = Withdraw(
            ImprovementRole.Retrospective,
            Implemented(suggestion, "RetryPolicy.cs already retries the clone."),
            suggestion);

        // Assert
        SuggestionStateChange change = suggestion.StateHistory[^1];
        change.ShouldSatisfyAllConditions(
            () => result.Drops.ShouldBeEmpty(),
            () => result.WithdrawalsKept.ShouldBe(1),
            () => suggestion.State.ShouldBe(SuggestionState.Withdrawn),
            () => change.From.ShouldBe(SuggestionState.Open),
            () => change.Reason.ShouldBe("implemented: RetryPolicy.cs already retries the clone."));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    public void WhenAnImplementedWithdrawalHasNoNote_DropsItAsSchemaInvalid(string? note)
    {
        // Arrange
        Suggestion suggestion = RaiseOpen(E1);

        // Act
        IntakeResult result = Withdraw(ImprovementRole.Retrospective, Implemented(suggestion, note), suggestion);

        // Assert
        result.Drops.ShouldHaveSingleItem().ShouldBe(
            new IntakeDrop(IntakeDropReason.SchemaInvalid, $"withdrawal of {suggestion.Id.Value}", "note"));
        suggestion.State.ShouldBe(SuggestionState.Open);
    }

    [Fact]
    public void WhenAnImplementedWithdrawalNamesADismissedSuggestion_RejectsIt()
    {
        // Arrange
        Suggestion suggestion = RaiseOpen(E1);
        suggestion.Dismiss(Text("Not now"), RaisedAt.AddDays(1));

        // Act
        IntakeResult result = Withdraw(ImprovementRole.Retrospective, Implemented(suggestion, "It is done."), suggestion);

        // Assert
        result.Drops.ShouldHaveSingleItem().ShouldBe(
            new IntakeDrop(IntakeDropReason.WithdrawalRejected, $"withdrawal of {suggestion.Id.Value}", "dismissed"));
        suggestion.State.ShouldBe(SuggestionState.Dismissed);
    }

    [Fact]
    public void WhenAFilingRequestIsPending_RejectsAnImplementedWithdrawal()
    {
        // Arrange
        Suggestion pending = RaiseOpen(E1);
        IssueText issueText = IssueText.Create("Name the test command", "Body").ShouldBeOfType<Result<IssueText>.Success>().Value;
        pending.RequestIssue(issueText, MonitoredRepositoryId.New(), WithdrawnAt.AddMinutes(-1));

        // Act
        IntakeResult result = Withdraw(ImprovementRole.Retrospective, Implemented(pending, "It is done."), pending);

        // Assert
        result.Drops.ShouldHaveSingleItem().ShouldBe(
            new IntakeDrop(IntakeDropReason.WithdrawalRejected, $"withdrawal of {pending.Id.Value}", "filing_requested"));
        pending.State.ShouldBe(SuggestionState.Open);
    }
}
