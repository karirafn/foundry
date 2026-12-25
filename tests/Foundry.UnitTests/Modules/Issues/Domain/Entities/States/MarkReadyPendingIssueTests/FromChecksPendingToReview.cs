using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.Events;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Testing;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Domain.Entities.States.MarkReadyPendingIssueTests;

/// <summary>
/// End to end from the checks gate: an unmarked pull request passes through <c>mark_ready_pending</c>, and the
/// mark-ready result decides whether review holds the latch.
/// </summary>
public sealed class FromChecksPendingToReview
{
    private const string Head = "4f2c9e1a7b3d5f6e8a0c2b4d6f8e0a1c3b5d7f9e";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WhenMarkReadyResolves_ReviewHoldsTheLatchOnlyWhenMarked(bool marked)
    {
        // Arrange
        ChecksPendingIssue checksPending = new IssueBuilder().ChecksPending();
        MarkReadyPendingIssue pending = checksPending
            .ToReview(new ChecksOutcome.Unfinished(), Head, DateTimeOffset.UtcNow)
            .ShouldBeOfType<MarkReadyPendingIssue>();

        // Act
        ReviewIssue review = pending.ResolveMarkReady(marked, DateTimeOffset.UtcNow);

        // Assert
        review.ShouldSatisfyAllConditions(
            () => review.Id.ShouldBe(checksPending.Id),
            () => review.IsPullRequestMarkedReady.ShouldBe(marked),
            () => checksPending.DomainEvents.OfType<IssueInReview>().ShouldBeEmpty(),
            () => pending.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<IssueInReview>());
    }
}
