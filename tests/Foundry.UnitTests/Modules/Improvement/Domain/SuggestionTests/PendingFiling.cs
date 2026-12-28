using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.Filing;
using Foundry.Modules.Improvement.Domain.Intake;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Shared;

using Shouldly;

using Xunit;

using static Foundry.UnitTests.Modules.Improvement.Domain.IntakeBuilder;

namespace Foundry.UnitTests.Modules.Improvement.Domain.SuggestionTests;

public sealed class PendingFiling
{
    private static readonly DateTimeOffset RequestedAt = RaisedAt.AddDays(1);
    private static readonly MonitoredRepositoryId Repository = MonitoredRepositoryId.New();
    private static readonly IssueText IssueText =
        IssueText.Create("Name the test command", "## Summary\n\nBody").ShouldBeOfType<Result<IssueText>.Success>().Value;
    private static readonly Withdrawal Superseded = new Withdrawal.Superseded(SuggestionId.New());

    private static Suggestion RaiseWithPendingRequest()
    {
        Suggestion suggestion = RaiseOpen(Entry("e1"));
        suggestion.RequestIssue(IssueText, Repository, RequestedAt).IsSuccess.ShouldBeTrue();
        return suggestion;
    }

    private static Suggestion RaiseOneVerdictShortOfStaleWithPendingRequest()
    {
        Suggestion suggestion = RaiseOpen(Entry("e1"));
        for (int verdict = 1; verdict < ImprovementThresholds.RetrospectivesUntilStale; verdict++)
        {
            suggestion.CountUncitedRetrospective(RaisedAt.AddHours(verdict), RoleRunId);
        }

        suggestion.RequestIssue(IssueText, Repository, RequestedAt).IsSuccess.ShouldBeTrue();
        return suggestion;
    }

    [Fact]
    public void WhenARequestIsPending_WithdrawReturnsFalseAndChangesNothing()
    {
        // Arrange
        Suggestion suggestion = RaiseWithPendingRequest();
        int historyBefore = suggestion.StateHistory.Count;

        // Act
        bool withdrawn = suggestion.Withdraw(Superseded, RequestedAt.AddMinutes(15).AddTicks(-1), RoleRunId);

        // Assert
        suggestion.ShouldSatisfyAllConditions(
            () => withdrawn.ShouldBeFalse(),
            () => suggestion.State.ShouldBe(SuggestionState.Open),
            () => suggestion.StateChangedAt.ShouldBe(RaisedAt),
            () => suggestion.StateHistory.Count.ShouldBe(historyBefore));
    }

    [Fact]
    public void WhenAPendingRequestHasExpired_Withdraws()
    {
        // Arrange
        Suggestion suggestion = RaiseWithPendingRequest();
        DateTimeOffset withdrawnAt = RequestedAt.AddMinutes(15);

        // Act
        bool withdrawn = suggestion.Withdraw(Superseded, withdrawnAt, RoleRunId);

        // Assert
        suggestion.ShouldSatisfyAllConditions(
            () => withdrawn.ShouldBeTrue(),
            () => suggestion.State.ShouldBe(SuggestionState.Withdrawn),
            () => suggestion.StateHistory[^1].ChangedAt.ShouldBe(withdrawnAt));
    }

    [Fact]
    public void WhenTheRequestFailed_Withdraws()
    {
        // Arrange
        Suggestion suggestion = RaiseWithPendingRequest();
        suggestion.RecordFilingFailed("Creating an issue returned 422.");

        // Act
        bool withdrawn = suggestion.Withdraw(Superseded, RequestedAt.AddMinutes(1), RoleRunId);

        // Assert
        withdrawn.ShouldBeTrue();
        suggestion.State.ShouldBe(SuggestionState.Withdrawn);
    }

    [Fact]
    public void WhenAWithdrawalCameWhileTheRequestWasPending_TheConfirmedIssueMovesItToIssueCreated()
    {
        // Arrange
        Suggestion suggestion = RaiseWithPendingRequest();
        suggestion.Withdraw(Superseded, RequestedAt.AddMinutes(1), RoleRunId);

        // Act
        bool created = suggestion.MarkIssueCreated(12, "https://github.com/owner/repo/issues/12", triggerLabelApplied: true, RequestedAt.AddMinutes(2));

        // Assert
        suggestion.ShouldSatisfyAllConditions(
            () => created.ShouldBeTrue(),
            () => suggestion.State.ShouldBe(SuggestionState.IssueCreated),
            () => suggestion.StateHistory[^1].From.ShouldBe(SuggestionState.Open),
            () => suggestion.FiledIssueNumber.ShouldBe(12));
    }

    [Fact]
    public void WhenARequestIsPending_CountUncitedRetrospectiveReturnsFalseAndKeepsTheCount()
    {
        // Arrange
        Suggestion suggestion = RaiseOneVerdictShortOfStaleWithPendingRequest();
        int countBefore = suggestion.UncitedRetrospectiveVerdicts;

        // Act
        bool stale = suggestion.CountUncitedRetrospective(RequestedAt.AddMinutes(15).AddTicks(-1), RoleRunId);

        // Assert
        suggestion.ShouldSatisfyAllConditions(
            () => stale.ShouldBeFalse(),
            () => suggestion.UncitedRetrospectiveVerdicts.ShouldBe(countBefore),
            () => suggestion.State.ShouldBe(SuggestionState.Open));
    }

    [Fact]
    public void WhenAPendingRequestHasExpired_CountUncitedRetrospectiveResumesFromTheHeldCount()
    {
        // Arrange
        Suggestion suggestion = RaiseOneVerdictShortOfStaleWithPendingRequest();

        // Act
        bool stale = suggestion.CountUncitedRetrospective(RequestedAt.AddMinutes(15), RoleRunId);

        // Assert
        stale.ShouldBeTrue();
        suggestion.State.ShouldBe(SuggestionState.Stale);
    }
}
