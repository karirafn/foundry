using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.ValueObjects;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Features.Metrics.IssueMetricsQueriesTests;

public sealed class Window : IssueMetricsQueriesFixture
{
    [Fact]
    public async Task AWindowThatDoesNotEndAfterItStartsIsRejected()
    {
        // Act & Assert
        await Should.ThrowAsync<ArgumentException>(() => Sut.GetLifecycleMetricsAsync(T0, T0, Ct));
        await Should.ThrowAsync<ArgumentException>(() => Sut.GetCompletedIssueIdsAsync(T0, T0.AddDays(-1), Ct));
    }

    [Fact]
    public async Task ARowAtTheWindowsEndIsOutsideIt()
    {
        // Arrange
        ChecksPendingIssue checksPending = await ChecksPendingAsync(NewIssue().FreshQueued(), T0);
        ReviewIssue review = await ToReviewAsync(checksPending, new ChecksOutcome.Passed(), T0.AddMinutes(30));
        await StepAsync(review, review.ReactToProviderIssueClosed(pullRequestMerged: false, WindowEnd)!);

        // Act
        IReadOnlyList<IssueId> completed = await Sut.GetCompletedIssueIdsAsync(WindowStart, WindowEnd, Ct);

        // Assert
        completed.ShouldBeEmpty();
    }

    [Fact]
    public async Task TheCompletedSetIsTheIssuesThatEnteredCompletedInTheWindowNewestFirst()
    {
        // Arrange
        ChecksPendingIssue first = await ChecksPendingAsync(NewIssue().FreshQueued(), T0);
        ReviewIssue firstReview = await ToReviewAsync(first, new ChecksOutcome.Passed(), T0.AddMinutes(30));
        await StepAsync(firstReview, firstReview.ReactToProviderIssueClosed(pullRequestMerged: false, T0.AddHours(1))!);
        ChecksPendingIssue second = await ChecksPendingAsync(NewIssue().FreshQueued(), T0);
        ReviewIssue secondReview = await ToReviewAsync(second, new ChecksOutcome.Passed(), T0.AddMinutes(30));
        await StepAsync(secondReview, secondReview.ReactToProviderIssueClosed(pullRequestMerged: false, T0.AddHours(2))!);
        await ChecksPendingAsync(NewIssue().FreshQueued(), T0);

        // Act
        IReadOnlyList<IssueId> completed = await Sut.GetCompletedIssueIdsAsync(WindowStart, WindowEnd, Ct);

        // Assert
        completed.ShouldBe([second.Id, first.Id]);
    }
}
