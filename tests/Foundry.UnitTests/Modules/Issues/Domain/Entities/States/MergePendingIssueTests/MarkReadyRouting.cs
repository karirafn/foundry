using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.Events;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Testing;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Domain.Entities.States.MergePendingIssueTests;

/// <summary>
/// A merge that failed open reaches review only once its pull request is marked ready (ADR 0120). The merge step marks
/// it ready before merging, so only a merge that failed open unmarked passes through <c>mark_ready_pending</c>.
/// </summary>
public sealed class MarkReadyRouting
{
    private const string Head = "4f2c9e1a7b3d5f6e8a0c2b4d6f8e0a1c3b5d7f9e";

    [Fact]
    public void WhenThePullRequestIsUnmarked_EntersMarkReadyPendingCarryingTheMergeOutcome()
    {
        // Arrange
        MergePendingIssue mergePending = new IssueBuilder().WithVerifiedHeadSha(Head).MergePending();
        MergeOutcome outcome = new MergeOutcome.Skipped(MergeSkipReasons.HeadMoved);

        // Act
        Issue next = mergePending.ToReview(outcome, DateTimeOffset.UtcNow);

        // Assert
        MarkReadyPendingIssue pending = next.ShouldBeOfType<MarkReadyPendingIssue>();
        pending.ShouldSatisfyAllConditions(
            () => pending.Id.ShouldBe(mergePending.Id),
            () => pending.MergeOutcome.ShouldBe(outcome),
            () => pending.VerifiedHeadSha.ShouldBe(Head),
            () => mergePending.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<IssueMarkReadyPending>()
                .IssueNumber.ShouldBe(mergePending.IssueNumber));
    }

    [Fact]
    public void WhenThePullRequestIsMarkedReady_EntersReviewWithoutMarkReadyPending()
    {
        // Arrange
        MergePendingIssue mergePending = new IssueBuilder().WithVerifiedHeadSha(Head).MergePending();
        mergePending.RecordPullRequestMarkedReady(mergePending.PullRequestUrl);

        // Act
        Issue next = mergePending.ToReview(new MergeOutcome.Disabled(), DateTimeOffset.UtcNow);

        // Assert
        next.ShouldBeOfType<ReviewIssue>().IsPullRequestMarkedReady.ShouldBeTrue();
        mergePending.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<IssueInReview>();
    }
}
