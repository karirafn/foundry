using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.Events;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Testing;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Domain.Entities.States.MarkReadyPendingIssueTests;

public sealed class ResolveMarkReady
{
    private const string Head = "0a1b2c3d4e5f60718293a4b5c6d7e8f901234567";
    private const string PullRequestUrl = "https://github.com/owner/repo/pull/42";

    private static readonly DateTimeOffset ResolvedAt = new(2026, 12, 17, 14, 5, 0, TimeSpan.Zero);

    private static MarkReadyPendingIssue Pending() =>
        new IssueBuilder()
            .WithIssueNumber(42)
            .WithBranchName("feat/42-mark-ready")
            .WithPullRequestUrl(PullRequestUrl)
            .WithFeedbackCutoffAt(new DateTimeOffset(2026, 12, 17, 13, 0, 0, TimeSpan.Zero))
            .WithRebaseOutcome(new RebaseOutcome.Rebased())
            .WithVerifiedHeadSha(Head)
            .MarkReadyPending();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WhenResolved_EntersReviewCarryingEveryFieldUnchanged(bool marked)
    {
        // Arrange
        MarkReadyPendingIssue pending = Pending();

        // Act
        ReviewIssue review = pending.ResolveMarkReady(marked, ResolvedAt);

        // Assert
        review.ShouldSatisfyAllConditions(
            () => review.Id.ShouldBe(pending.Id),
            () => review.EnteredStateAt.ShouldBe(ResolvedAt),
            () => review.WorkerRunId.ShouldBe(pending.WorkerRunId),
            () => review.BranchName.ShouldBe(pending.BranchName),
            () => review.PullRequestUrl.ShouldBe(pending.PullRequestUrl),
            () => review.FeedbackCutoffAt.ShouldBe(pending.FeedbackCutoffAt),
            () => review.ChecksOutcome.ShouldBe(pending.ChecksOutcome),
            () => review.RebaseOutcome.ShouldBe(pending.RebaseOutcome),
            () => review.RebaseConflictAttempts.ShouldBe(pending.RebaseConflictAttempts),
            () => review.VerifiedHeadSha.ShouldBe(Head),
            () => review.ReviewOutcome.ShouldBe(pending.ReviewOutcome),
            () => review.MergeOutcome.ShouldBe(pending.MergeOutcome),
            () => review.AutoMerge.ShouldBe(pending.AutoMerge));
    }

    [Fact]
    public void WhenMarked_ReviewRecordsThePullRequestMarkedReady()
    {
        // Arrange
        MarkReadyPendingIssue pending = Pending();

        // Act
        ReviewIssue review = pending.ResolveMarkReady(marked: true, ResolvedAt);

        // Assert
        review.ShouldSatisfyAllConditions(
            () => review.IsPullRequestMarkedReady.ShouldBeTrue(),
            () => review.MarkedReadyPullRequestUrl.ShouldBe(PullRequestUrl));
    }

    [Fact]
    public void WhenNotMarked_ReviewLeavesThePullRequestUnmarked()
    {
        // Arrange
        MarkReadyPendingIssue pending = Pending();

        // Act
        ReviewIssue review = pending.ResolveMarkReady(marked: false, ResolvedAt);

        // Assert
        review.IsPullRequestMarkedReady.ShouldBeFalse();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WhenResolved_RaisesIssueInReviewOnce(bool marked)
    {
        // Arrange
        MarkReadyPendingIssue pending = Pending();

        // Act
        pending.ResolveMarkReady(marked, ResolvedAt);

        // Assert
        IssueInReview raised = pending.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<IssueInReview>();
        raised.ShouldSatisfyAllConditions(
            () => raised.IssueId.ShouldBe(pending.Id),
            () => raised.MonitoredRepositoryId.ShouldBe(pending.MonitoredRepositoryId),
            () => raised.IssueNumber.ShouldBe(42));
    }
}
