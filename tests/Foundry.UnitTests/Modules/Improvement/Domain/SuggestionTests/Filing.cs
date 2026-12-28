using Foundry.Modules.Improvement.Contracts.Events;
using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.Filing;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Shared;

using Shouldly;

using Xunit;

using static Foundry.UnitTests.Modules.Improvement.Domain.IntakeBuilder;

namespace Foundry.UnitTests.Modules.Improvement.Domain.SuggestionTests;

public sealed class Filing
{
    private const string IssueUrl = "https://github.com/owner/repo/issues/12";

    private static readonly DateTimeOffset RequestedAt = RaisedAt.AddDays(1);
    private static readonly MonitoredRepositoryId Repository = MonitoredRepositoryId.New();
    private static readonly IssueText Text =
        IssueText.Create("Name the test command", "## Summary\n\nBody").ShouldBeOfType<Result<IssueText>.Success>().Value;

    [Fact]
    public void WhenAnOpenSuggestionRequestsAnIssue_RaisesTheRequestWithTheTriggerAndTypeLabels()
    {
        // Arrange
        Suggestion suggestion = RaiseOpen(Entry("e1"));

        // Act
        Result result = suggestion.RequestIssue(Text, Repository, RequestedAt);

        // Assert
        SuggestionIssueRequested requested = suggestion.IntegrationEvents.ShouldHaveSingleItem().ShouldBeOfType<SuggestionIssueRequested>();
        requested.ShouldSatisfyAllConditions(
            () => result.IsSuccess.ShouldBeTrue(),
            () => requested.SuggestionId.ShouldBe(suggestion.Id.Value),
            () => requested.RepositoryId.ShouldBe(Repository.Value),
            () => requested.Title.ShouldBe(Text.Title),
            () => requested.Body.ShouldBe(Text.Body),
            () => requested.Labels.ShouldBe(["foundry", "feature"]),
            () => suggestion.FilingStatus.ShouldBe(FilingStatus.Requested),
            () => suggestion.FilingRepositoryId.ShouldBe(Repository));
    }

    [Fact]
    public void WhenARequestIsPending_RefusesASecondOne()
    {
        // Arrange
        Suggestion suggestion = RaiseOpen(Entry("e1"));
        suggestion.RequestIssue(Text, Repository, RequestedAt);

        // Act
        Result result = suggestion.RequestIssue(Text, Repository, RequestedAt);

        // Assert
        result.ShouldBeOfType<Result.Failure>().Error.Code.ShouldBe(SuggestionFilingErrors.RequestPendingCode);
    }

    [Fact]
    public void WhenAPendingRequestIsJustInsideItsExpiry_RefusesASecondOne()
    {
        // Arrange
        Suggestion suggestion = RaiseOpen(Entry("e1"));
        suggestion.RequestIssue(Text, Repository, RequestedAt);

        // Act
        Result result = suggestion.RequestIssue(Text, Repository, RequestedAt.AddMinutes(15).AddTicks(-1));

        // Assert
        result.ShouldBeOfType<Result.Failure>().Error.Code.ShouldBe(SuggestionFilingErrors.RequestPendingCode);
    }

    [Fact]
    public void WhenAPendingRequestHasExpired_AcceptsANewRequestAndRaisesItAgain()
    {
        // Arrange
        Suggestion suggestion = RaiseOpen(Entry("e1"));
        suggestion.RequestIssue(Text, Repository, RequestedAt);
        suggestion.ClearIntegrationEvents();
        DateTimeOffset retriedAt = RequestedAt.AddMinutes(15);

        // Act
        Result result = suggestion.RequestIssue(Text, Repository, retriedAt);

        // Assert
        suggestion.ShouldSatisfyAllConditions(
            () => result.IsSuccess.ShouldBeTrue(),
            () => suggestion.IntegrationEvents.ShouldHaveSingleItem().ShouldBeOfType<SuggestionIssueRequested>(),
            () => suggestion.FilingRequestedAt.ShouldBe(retriedAt));
    }

    [Fact]
    public void WhenTheSuggestionIsNotOpen_RefusesTheRequest()
    {
        // Arrange
        Suggestion suggestion = RaiseOpen(Entry("e1"));
        suggestion.Dismiss(Text("Already planned"), RequestedAt);

        // Act
        Result result = suggestion.RequestIssue(Text, Repository, RequestedAt);

        // Assert
        result.ShouldBeOfType<Result.Failure>().Error.Code.ShouldBe(SuggestionFilingErrors.NotOpenCode);
    }

    [Theory]
    [InlineData(true, "filed")]
    [InlineData(false, "filed_without_trigger_label")]
    public void WhenTheIssueIsFiled_MovesToIssueCreatedWithItsNumberAndUrl(bool triggerLabelApplied, string expected)
    {
        // Arrange
        Suggestion suggestion = RaiseOpen(Entry("e1"));
        suggestion.RequestIssue(Text, Repository, RequestedAt);

        // Act
        bool created = suggestion.MarkIssueCreated(12, IssueUrl, triggerLabelApplied, RequestedAt.AddMinutes(1));

        // Assert
        suggestion.ShouldSatisfyAllConditions(
            () => created.ShouldBeTrue(),
            () => suggestion.State.ShouldBe(SuggestionState.IssueCreated),
            () => suggestion.StateHistory[^1].Reason.ShouldBe("issue created"),
            () => suggestion.FiledIssueNumber.ShouldBe(12),
            () => suggestion.FiledIssueUrl.ShouldBe(IssueUrl),
            () => FilingStatusTokens.Table.ToToken(suggestion.FilingStatus!.Value).ShouldBe(expected));
    }

    [Fact]
    public void WhenFilingFails_RecordsTheReasonAndAllowsANewRequest()
    {
        // Arrange
        Suggestion suggestion = RaiseOpen(Entry("e1"));
        suggestion.RequestIssue(Text, Repository, RequestedAt);

        // Act
        bool recorded = suggestion.RecordFilingFailed("Creating an issue returned 422.");
        Result again = suggestion.RequestIssue(Text, Repository, RequestedAt.AddHours(1));

        // Assert
        suggestion.ShouldSatisfyAllConditions(
            () => recorded.ShouldBeTrue(),
            () => suggestion.State.ShouldBe(SuggestionState.Open),
            () => again.IsSuccess.ShouldBeTrue(),
            () => suggestion.FilingFailureReason.ShouldBeNull());
    }

    [Fact]
    public void WhenFilingFailsWithNoRequestPending_ChangesNothing()
    {
        // Arrange
        Suggestion suggestion = RaiseOpen(Entry("e1"));

        // Act
        bool recorded = suggestion.RecordFilingFailed("refused");

        // Assert
        recorded.ShouldBeFalse();
        suggestion.FilingStatus.ShouldBeNull();
    }
}
