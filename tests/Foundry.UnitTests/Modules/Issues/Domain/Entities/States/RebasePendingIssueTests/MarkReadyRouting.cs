using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.Events;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Testing;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Domain.Entities.States.RebasePendingIssueTests;

/// <summary>
/// A resolved Before Ready rebase and a failed catch-up reach review only once the pull request is marked ready
/// (ADR 0120).
/// </summary>
public sealed class MarkReadyRouting
{
    private const string Head = "4f2c9e1a7b3d5f6e8a0c2b4d6f8e0a1c3b5d7f9e";

    [Fact]
    public void WhenABeforeReadyRebaseResolvesOnAnUnmarkedPullRequest_EntersMarkReadyPendingRecordingTheRebase()
    {
        // Arrange
        RebasePendingIssue rebasePending = new IssueBuilder().WithVerifiedHeadSha(Head).RebasePendingBeforeReady();

        // Act
        Issue next = rebasePending.ResolveRebase(new RebaseOutcome.UpToDate(), DateTimeOffset.UtcNow);

        // Assert
        MarkReadyPendingIssue pending = next.ShouldBeOfType<MarkReadyPendingIssue>();
        pending.ShouldSatisfyAllConditions(
            () => pending.Id.ShouldBe(rebasePending.Id),
            () => pending.RebaseOutcome.ShouldBe(new RebaseOutcome.UpToDate()),
            () => pending.VerifiedHeadSha.ShouldBe(Head),
            () => rebasePending.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<IssueMarkReadyPending>()
                .IssueNumber.ShouldBe(rebasePending.IssueNumber));
    }

    [Fact]
    public void WhenABeforeReadyRebaseResolvesOnAMarkedPullRequest_EntersReviewWithoutMarkReadyPending()
    {
        // Arrange
        RebasePendingIssue rebasePending = new IssueBuilder().WithVerifiedHeadSha(Head).RebasePendingBeforeReady();
        rebasePending.RecordPullRequestMarkedReady(rebasePending.PullRequestUrl);

        // Act
        Issue next = rebasePending.ResolveRebase(new RebaseOutcome.UpToDate(), DateTimeOffset.UtcNow);

        // Assert
        next.ShouldBeOfType<ReviewIssue>().IsPullRequestMarkedReady.ShouldBeTrue();
        rebasePending.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<IssueInReview>();
    }

    [Fact]
    public void WhenACatchUpFailsOnAnUnmarkedPullRequest_EntersMarkReadyPendingAsCatchUpFailed()
    {
        // Arrange
        RebasePendingIssue rebasePending = new IssueBuilder().WithVerifiedHeadSha(Head).RebasePendingForCatchUp();

        // Act
        Issue next = rebasePending.ResolveRebase(new RebaseOutcome.Disabled(), DateTimeOffset.UtcNow);

        // Assert
        MarkReadyPendingIssue pending = next.ShouldBeOfType<MarkReadyPendingIssue>();
        pending.ShouldSatisfyAllConditions(
            () => pending.MergeOutcome.ShouldBe(new MergeOutcome.Skipped(MergeSkipReasons.CatchUpFailed)),
            () => pending.RebaseOutcome.ShouldBe(new RebaseOutcome.Disabled()),
            () => rebasePending.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<IssueMarkReadyPending>()
                .IssueNumber.ShouldBe(rebasePending.IssueNumber));
    }

    [Fact]
    public void WhenACatchUpFailsOnAMarkedPullRequest_EntersReviewWithoutMarkReadyPending()
    {
        // Arrange
        RebasePendingIssue rebasePending = new IssueBuilder().WithVerifiedHeadSha(Head).RebasePendingForCatchUp();
        rebasePending.RecordPullRequestMarkedReady(rebasePending.PullRequestUrl);

        // Act
        Issue next = rebasePending.ResolveRebase(new RebaseOutcome.Disabled(), DateTimeOffset.UtcNow);

        // Assert
        next.ShouldBeOfType<ReviewIssue>().IsPullRequestMarkedReady.ShouldBeTrue();
        rebasePending.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<IssueInReview>();
    }
}
