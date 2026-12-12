using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Testing;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Domain.ValueObjects.DispatchOrderKeyTests;

public sealed class FactoryTests
{
    [Fact]
    public void WhenFreshQueued_BuildsKeyWithTierRankFour()
    {
        // Arrange
        int issueNumber = 42;
        FreshQueuedIssue freshQueued = new IssueBuilder().WithIssueNumber(issueNumber).FreshQueued();
        int position = 3;

        // Act
        DispatchOrderKey key = DispatchOrderKey.For(freshQueued, position);

        // Assert
        key.ShouldSatisfyAllConditions(
            () => key.TierRank.ShouldBe(4),
            () => key.Position.ShouldBe(3),
            () => key.IssueNumber.ShouldBe(42),
            () => key.Id.ShouldBe(freshQueued.Id));
    }

    [Fact]
    public void WhenRevisionQueued_BuildsKeyWithTierRankZero()
    {
        // Arrange
        int issueNumber = 42;
        RevisionQueuedIssue revisionQueued = new IssueBuilder()
            .WithIssueNumber(issueNumber)
            .WithReviewComments([new ReviewComment("Please fix the formatting.")])
            .RevisionQueued();
        int position = 1;

        // Act
        DispatchOrderKey key = DispatchOrderKey.For(revisionQueued, position);

        // Assert
        key.ShouldSatisfyAllConditions(
            () => key.TierRank.ShouldBe(0),
            () => key.Position.ShouldBe(1),
            () => key.IssueNumber.ShouldBe(42),
            () => key.Id.ShouldBe(revisionQueued.Id));
    }

    [Fact]
    public void WhenContinuationQueued_BuildsKeyWithTierRankTwo()
    {
        // Arrange
        int issueNumber = 42;
        ContinuationQueuedIssue continuationQueued = new IssueBuilder()
            .WithIssueNumber(issueNumber)
            .ContinuableFailed()
            .Retry(DateTimeOffset.UtcNow);
        int position = 2;

        // Act
        DispatchOrderKey key = DispatchOrderKey.For(continuationQueued, position);

        // Assert
        key.ShouldSatisfyAllConditions(
            () => key.TierRank.ShouldBe(2),
            () => key.Position.ShouldBe(2),
            () => key.IssueNumber.ShouldBe(42),
            () => key.Id.ShouldBe(continuationQueued.Id));
    }

    [Fact]
    public void WhenLowerNumberDetectedLater_SortsBeforeHigherNumberDetectedEarlier()
    {
        // Arrange — #12 detected after #50 in the same repository and tier
        DateTimeOffset baseTime = new(2025, 6, 1, 0, 0, 0, TimeSpan.Zero);
        FreshQueuedIssue issue50 = new IssueBuilder()
            .WithIssueNumber(50)
            .WithDetectedAt(baseTime)
            .WithTransitionedAt(baseTime.AddHours(2))
            .FreshQueued();
        FreshQueuedIssue issue12 = new IssueBuilder()
            .WithIssueNumber(12)
            .WithDetectedAt(baseTime.AddHours(1))
            .WithTransitionedAt(baseTime.AddHours(2))
            .FreshQueued();

        // Act
        DispatchOrderKey key12 = DispatchOrderKey.For(issue12, position: 0);
        DispatchOrderKey key50 = DispatchOrderKey.For(issue50, position: 0);

        // Assert
        (key12 < key50).ShouldBeTrue();
    }

    [Fact]
    public void WhenQueuedIssueStarted_KeyCarriesItsStartedAt()
    {
        // Arrange
        DateTimeOffset claimedAt = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
        FreshQueuedIssue started = new IssueBuilder().WithTransitionedAt(claimedAt).FreshQueued();

        // Act
        DispatchOrderKey key = DispatchOrderKey.For(started, position: 0);

        // Assert
        key.StartedAt.ShouldBe(claimedAt);
    }

    [Fact]
    public void WhenTriageQueuedAndNeverClaimed_KeyHasNoStartedAt()
    {
        // Arrange
        TriageQueuedIssue unstarted = new IssueBuilder().TriageQueued();

        // Act
        DispatchOrderKey key = DispatchOrderKey.For(unstarted, position: 0);

        // Assert
        key.StartedAt.ShouldBeNull();
    }

    [Fact]
    public void WhenPostmortemIssueStarted_KeyRanksByStartedAtAfterEveryIssueTier()
    {
        // Arrange
        DateTimeOffset claimedAt = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
        CompletedIssue finished = new IssueBuilder().WithIssueNumber(7).WithTransitionedAt(claimedAt).Completed();

        // Act
        DispatchOrderKey key = DispatchOrderKey.ForPostmortem(finished, requestedAt: claimedAt.AddDays(1), position: 2);

        // Assert
        key.ShouldSatisfyAllConditions(
            () => key.StartedAt.ShouldBe(claimedAt),
            () => key.TierRank.ShouldBe(5),
            () => key.Position.ShouldBe(2),
            () => key.IssueNumber.ShouldBe(7),
            () => key.Id.ShouldBe(finished.Id));
    }

    [Fact]
    public void WhenPostmortemIssueHasNoStartedAt_KeyRanksByRequestedAt()
    {
        // Arrange
        DateTimeOffset requestedAt = new(2026, 12, 2, 9, 0, 0, TimeSpan.Zero);
        TriageQueuedIssue neverClaimed = new IssueBuilder().TriageQueued();

        // Act
        DispatchOrderKey key = DispatchOrderKey.ForPostmortem(neverClaimed, requestedAt, position: 0);

        // Assert
        key.StartedAt.ShouldBe(requestedAt);
    }
}
