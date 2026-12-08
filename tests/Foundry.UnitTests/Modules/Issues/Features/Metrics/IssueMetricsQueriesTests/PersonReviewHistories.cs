using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Shared;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Features.Metrics.IssueMetricsQueriesTests;

public sealed class PersonReviewHistories : IssueMetricsQueriesFixture
{
    [Fact]
    public async Task PersonFeedbackEndsTheReviewStayAndIsRecorded()
    {
        // Arrange
        ReviewIssue review = await ToReviewAsync(await ChecksPendingAsync(NewIssue().FreshQueued(), T0), new ChecksOutcome.Passed(), T0.AddMinutes(30));
        await StepAsync(review, review.Revise([new ReviewComment("Please rename it.")], T0.AddMinutes(40)));

        // Act
        IReadOnlyList<PersonReviewHistory> histories = await HistoriesAsync(review.Id);

        // Assert
        PersonReviewHistory history = histories.ShouldHaveSingleItem();
        history.ShouldSatisfyAllConditions(
            () => history.IssueId.ShouldBe(review.Id),
            () => history.Stays.ShouldBe([new PersonReviewStay(T0.AddMinutes(30), T0.AddMinutes(40))]),
            () => history.FeedbackAt.ShouldBe([T0.AddMinutes(40)]));
    }

    [Fact]
    public async Task AReviewStillOpenHasNoLeavingTime()
    {
        // Arrange
        ReviewIssue review = await ToReviewAsync(await ChecksPendingAsync(NewIssue().FreshQueued(), T0), new ChecksOutcome.Passed(), T0.AddMinutes(30));

        // Act
        IReadOnlyList<PersonReviewHistory> histories = await HistoriesAsync(review.Id);

        // Assert
        histories.ShouldHaveSingleItem().Stays.ShouldBe([new PersonReviewStay(T0.AddMinutes(30), null)]);
    }

    [Fact]
    public async Task EachReturnToReviewIsItsOwnStay()
    {
        // Arrange
        ReviewIssue review = await ToReviewAsync(await ChecksPendingAsync(NewIssue().FreshQueued(), T0), new ChecksOutcome.Passed(), T0.AddMinutes(30));
        ChecksPendingIssue recheck = await StepAsync(review, review.RecheckAfterHeadMoved(T0.AddMinutes(35)));
        await ToReviewAsync(recheck, new ChecksOutcome.Passed(), T0.AddMinutes(40));

        // Act
        IReadOnlyList<PersonReviewHistory> histories = await HistoriesAsync(review.Id);

        // Assert
        histories.ShouldHaveSingleItem().Stays.ShouldBe(
        [
            new PersonReviewStay(T0.AddMinutes(30), T0.AddMinutes(35)),
            new PersonReviewStay(T0.AddMinutes(40), null),
        ]);
    }

    [Fact]
    public async Task ARevisionQueuedForAnotherTriggerIsNoFeedback()
    {
        // Arrange
        ChecksPendingIssue checksPending = await ChecksPendingAsync(NewIssue().FreshQueued(), T0);
        ReviewIssue review = await ToReviewAsync(
            checksPending,
            new ChecksOutcome.StillFailing([new FailingCheck("ci/build", "failure", null)]),
            T0.AddMinutes(30));
        await StepAsync(review, review.FixChecks(T0.AddMinutes(40))!);

        // Act
        IReadOnlyList<PersonReviewHistory> histories = await HistoriesAsync(review.Id);

        // Assert
        histories.ShouldHaveSingleItem().FeedbackAt.ShouldBeEmpty();
    }

    [Fact]
    public async Task OnlyTheAskedIssuesAreReturned()
    {
        // Arrange
        ReviewIssue asked = await ToReviewAsync(await ChecksPendingAsync(NewIssue().FreshQueued(), T0), new ChecksOutcome.Passed(), T0.AddMinutes(30));
        await ToReviewAsync(await ChecksPendingAsync(NewIssue().FreshQueued(), T0), new ChecksOutcome.Passed(), T0.AddMinutes(30));

        // Act
        IReadOnlyList<PersonReviewHistory> histories = await HistoriesAsync(asked.Id, IssueId.New());

        // Assert
        histories.Select(history => history.IssueId).ShouldBe([asked.Id]);
    }

    private Task<IReadOnlyList<PersonReviewHistory>> HistoriesAsync(params IssueId[] issueIds) =>
        Sut.GetPersonReviewHistoryAsync(issueIds, Ct);
}
