using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Workers.Contracts;
using Foundry.Testing;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Domain.Entities.States.MarkReadyPendingIssueTests;

/// <summary>
/// Each way into review has a mark-ready-pending twin that carries exactly what the review factory would, so the
/// issue enters review unchanged once its pull request is marked ready.
/// </summary>
public sealed class Factories
{
    private const string Head = "0a1b2c3d4e5f60718293a4b5c6d7e8f901234567";

    private static readonly DateTimeOffset TransitionedAt = new(2026, 12, 17, 14, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset FeedbackCutoffAt = new(2026, 12, 17, 13, 0, 0, TimeSpan.Zero);

    private sealed record CarriedFields(
        IssueId Id,
        int IssueNumber,
        WorkerRunId WorkerRunId,
        string BranchName,
        string PullRequestUrl,
        DateTimeOffset FeedbackCutoffAt,
        ChecksOutcome ChecksOutcome,
        RebaseOutcome? RebaseOutcome,
        int RebaseConflictAttempts,
        string? VerifiedHeadSha,
        ReviewOutcome? ReviewOutcome,
        MergeOutcome? MergeOutcome,
        bool AutoMerge,
        DateTimeOffset EnteredStateAt);

    private static CarriedFields Of(ReviewIssue review) => new(
        review.Id,
        review.IssueNumber,
        review.WorkerRunId,
        review.BranchName,
        review.PullRequestUrl,
        review.FeedbackCutoffAt,
        review.ChecksOutcome,
        review.RebaseOutcome,
        review.RebaseConflictAttempts,
        review.VerifiedHeadSha,
        review.ReviewOutcome,
        review.MergeOutcome,
        review.AutoMerge,
        review.EnteredStateAt);

    private static CarriedFields Of(MarkReadyPendingIssue pending) => new(
        pending.Id,
        pending.IssueNumber,
        pending.WorkerRunId,
        pending.BranchName,
        pending.PullRequestUrl,
        pending.FeedbackCutoffAt,
        pending.ChecksOutcome,
        pending.RebaseOutcome,
        pending.RebaseConflictAttempts,
        pending.VerifiedHeadSha,
        pending.ReviewOutcome,
        pending.MergeOutcome,
        pending.AutoMerge,
        pending.EnteredStateAt);

    private static IssueBuilder Builder() =>
        new IssueBuilder()
            .WithIssueNumber(42)
            .WithBranchName("feat/42-mark-ready")
            .WithPullRequestUrl("https://github.com/owner/repo/pull/42")
            .WithFeedbackCutoffAt(FeedbackCutoffAt)
            .WithRebaseOutcome(new RebaseOutcome.Skipped("provider-error"))
            .WithVerifiedHeadSha(Head)
            .WithAutoMerge(true);

    [Fact]
    public void FromChecksPending_CarriesWhatReviewWouldCarry()
    {
        // Arrange
        ChecksPendingIssue source = Builder().ChecksPending();
        ChecksOutcome outcome = new ChecksOutcome.Passed();

        // Act
        MarkReadyPendingIssue pending = MarkReadyPendingIssue.FromChecksPending(source, outcome, Head, TransitionedAt);

        // Assert
        Of(pending).ShouldBe(Of(ReviewIssue.FromChecksPending(source, outcome, Head, TransitionedAt)));
    }

    [Fact]
    public void FromFailedCatchUp_CarriesWhatReviewWouldCarry()
    {
        // Arrange
        RebasePendingIssue source = Builder().RebasePendingForCatchUp();
        RebaseOutcome outcome = new RebaseOutcome.Conflict();

        // Act
        MarkReadyPendingIssue pending = MarkReadyPendingIssue.FromFailedCatchUp(source, outcome, TransitionedAt);

        // Assert
        Of(pending).ShouldBe(Of(ReviewIssue.FromFailedCatchUp(source, outcome, TransitionedAt)));
    }

    [Fact]
    public void FromBeforeReady_CarriesWhatReviewWouldCarry()
    {
        // Arrange
        RebasePendingIssue source = Builder().RebasePendingBeforeReadyFromSkippedReview();
        RebaseOutcome outcome = new RebaseOutcome.Rebased();

        // Act
        MarkReadyPendingIssue pending = MarkReadyPendingIssue.FromBeforeReady(source, outcome, TransitionedAt);

        // Assert
        Of(pending).ShouldBe(Of(ReviewIssue.FromBeforeReady(source, outcome, TransitionedAt)));
    }

    [Fact]
    public void FromReviewInProgress_CarriesWhatReviewWouldCarry()
    {
        // Arrange
        ReviewInProgressIssue source = Builder().ReviewInProgress();

        // Act
        MarkReadyPendingIssue pending = MarkReadyPendingIssue.FromReviewInProgress(source, TransitionedAt);

        // Assert
        Of(pending).ShouldBe(Of(ReviewIssue.FromReviewInProgress(source, TransitionedAt)));
    }

    [Fact]
    public void FromMergePending_CarriesWhatReviewWouldCarry()
    {
        // Arrange
        MergePendingIssue source = Builder().MergePending();
        MergeOutcome outcome = new MergeOutcome.Skipped("provider-error");

        // Act
        MarkReadyPendingIssue pending = MarkReadyPendingIssue.FromMergePending(source, outcome, TransitionedAt);

        // Assert
        Of(pending).ShouldBe(Of(ReviewIssue.FromMergePending(source, outcome, TransitionedAt)));
    }

    [Fact]
    public void FromAnySource_RaisesNoEventOfItsOwn()
    {
        // Act
        MarkReadyPendingIssue pending = Builder().MarkReadyPending();

        // Assert
        pending.DomainEvents.ShouldBeEmpty();
    }
}
