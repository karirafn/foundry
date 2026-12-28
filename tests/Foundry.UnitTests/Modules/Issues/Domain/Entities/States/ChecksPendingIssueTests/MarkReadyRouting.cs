using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.Events;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Testing;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Domain.Entities.States.ChecksPendingIssueTests;

/// <summary>
/// An issue reaches review only once its pull request is marked ready (ADR 0120): the checks gate routes to
/// <c>mark_ready_pending</c> while the current pull request is unmarked, and straight to review once it is.
/// </summary>
public sealed class MarkReadyRouting
{
    private const string Head = "4f2c9e1a7b3d5f6e8a0c2b4d6f8e0a1c3b5d7f9e";

    [Fact]
    public void WhenThePullRequestIsUnmarked_EntersMarkReadyPendingCarryingTheVerdictAndHead()
    {
        // Arrange
        ChecksPendingIssue checksPending = new IssueBuilder().ChecksPending();
        ChecksOutcome outcome = new ChecksOutcome.NoneDetected();

        // Act
        Issue next = checksPending.ToReview(outcome, Head, DateTimeOffset.UtcNow);

        // Assert
        MarkReadyPendingIssue pending = next.ShouldBeOfType<MarkReadyPendingIssue>();
        pending.ShouldSatisfyAllConditions(
            () => pending.Id.ShouldBe(checksPending.Id),
            () => pending.ChecksOutcome.ShouldBe(outcome),
            () => pending.VerifiedHeadSha.ShouldBe(Head),
            () => pending.PullRequestUrl.ShouldBe(checksPending.PullRequestUrl));
    }

    [Fact]
    public void WhenThePullRequestIsUnmarked_RaisesIssueMarkReadyPendingAndNotIssueInReview()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        ChecksPendingIssue checksPending = new IssueBuilder()
            .WithMonitoredRepositoryId(repositoryId)
            .ChecksPending();

        // Act
        checksPending.ToReview(new ChecksOutcome.Passed(), Head, DateTimeOffset.UtcNow);

        // Assert
        IssueMarkReadyPending domainEvent = checksPending.DomainEvents
            .ShouldHaveSingleItem()
            .ShouldBeOfType<IssueMarkReadyPending>();
        domainEvent.ShouldSatisfyAllConditions(
            () => domainEvent.IssueId.ShouldBe(checksPending.Id),
            () => domainEvent.MonitoredRepositoryId.ShouldBe(repositoryId),
            () => domainEvent.IssueNumber.ShouldBe(checksPending.IssueNumber));
    }

    [Fact]
    public void WhenAFailingVerdictResolvesToReviewOnAnUnmarkedPullRequest_EntersMarkReadyPending()
    {
        // Arrange
        ChecksPendingIssue checksPending = new IssueBuilder().ChecksPending();

        // Act
        Issue next = checksPending.ResolveVerdict(
            new ChecksOutcome.Unfinished(),
            autoMerge: false,
            reviewPullRequests: false,
            Head,
            DateTimeOffset.UtcNow);

        // Assert
        next.ShouldBeOfType<MarkReadyPendingIssue>();
    }

    [Fact]
    public void WhenThePullRequestIsMarkedReady_EntersReviewWithoutMarkReadyPending()
    {
        // Arrange: Foundry marked this pull request ready earlier; a person's later re-draft stands.
        ChecksPendingIssue checksPending = new IssueBuilder().ChecksPending();
        checksPending.RecordPullRequestMarkedReady(checksPending.PullRequestUrl);

        // Act
        Issue next = checksPending.ToReview(new ChecksOutcome.Passed(), Head, DateTimeOffset.UtcNow);

        // Assert
        next.ShouldBeOfType<ReviewIssue>().IsPullRequestMarkedReady.ShouldBeTrue();
        checksPending.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<IssueInReview>();
    }
}
