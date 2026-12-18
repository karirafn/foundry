using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;
using Foundry.Testing;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Domain.Entities.States.RevisionInProgressIssueTests;

/// <summary>
/// The cutoff each of the two completion transitions carries forward, per revision trigger kind (issues #751, #925).
/// A trigger that consumed no comments keeps the cutoff of the state it started from, so a comment posted while the
/// issue waited, or while the run was working, is still read by the next review pass.
/// </summary>
public sealed class FeedbackCutoff
{
    private static readonly DateTimeOffset PriorCutoffAt = new(2026, 6, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset CommentWhileWaitingAt = new(2026, 6, 1, 10, 30, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset NewestConsumedCommentAt = new(2026, 6, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset RunStartedAt = new(2026, 6, 1, 11, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset CommentDuringRunAt = new(2026, 6, 1, 11, 30, 0, TimeSpan.Zero);

    public static TheoryData<string> Transitions =>
    [
        nameof(RevisionInProgressIssue.MarkRebasePending),
        nameof(RevisionInProgressIssue.MarkUnchangedRebasePending),
    ];

    [Theory]
    [MemberData(nameof(Transitions))]
    public void WhenFailedChecksTrigger_CutoffIsTheChecksPendingCutoffItStartedFrom(string transition)
    {
        // Arrange
        RevisionInProgressIssue revisionInProgress = FailedChecksRevision();

        // Act
        DateTimeOffset cutoff = Complete(revisionInProgress, transition);

        // Assert
        cutoff.ShouldBe(PriorCutoffAt);
    }

    [Theory]
    [MemberData(nameof(Transitions))]
    public void WhenRebaseConflictTrigger_CutoffIsTheRebasePendingCutoffItStartedFrom(string transition)
    {
        // Arrange
        RevisionInProgressIssue revisionInProgress = RebaseConflictRevision();

        // Act
        DateTimeOffset cutoff = Complete(revisionInProgress, transition);

        // Assert
        cutoff.ShouldBe(PriorCutoffAt);
    }

    [Theory]
    [MemberData(nameof(Transitions))]
    public void WhenInputProvidedTrigger_CutoffIsRunStartedAtSoTheAnswerIsNotReadAgain(string transition)
    {
        // Arrange
        AwaitingInputIssue awaiting = new IssueBuilder().AwaitingInputPosted(RunStartedAt.AddHours(-2));
        RevisionInProgressIssue revisionInProgress = ((RevisionQueuedIssue)awaiting.ProvideInput(ClarificationInput.FromComments("Use Postgres."), RunStartedAt.AddHours(-1), DateTimeOffset.UtcNow))
            .Claim(WorkerRunId.New(), DateTimeOffset.UtcNow);

        // Act
        DateTimeOffset cutoff = Complete(revisionInProgress, transition);

        // Assert
        cutoff.ShouldBe(RunStartedAt);
    }

    [Theory]
    [MemberData(nameof(Transitions))]
    public void WhenSpecChangedTrigger_CutoffIsRunStartedAt(string transition)
    {
        // Arrange
        TriageInProgressIssue triaging = TriageQueuedIssue
            .HoldingOpenWork(new IssueBuilder().TriageQueued(), OpenWork.Of("feat/1-fix", "https://github.com/o/r/pull/2"), RunStartedAt)
            .Claim(WorkerRunId.New(), RunStartedAt);
        RevisionInProgressIssue revisionInProgress =
            ((RevisionQueuedIssue)triaging.MarkReady(new TriageVerdict.Ready(IssueKind.Feature, RunStartedAt), [], RunStartedAt))
                .Claim(WorkerRunId.New(), DateTimeOffset.UtcNow);

        // Act
        DateTimeOffset cutoff = Complete(revisionInProgress, transition);

        // Assert
        cutoff.ShouldBe(RunStartedAt);
    }

    [Theory]
    [MemberData(nameof(Transitions))]
    public void WhenNonFeedbackTrigger_CommentPostedWhileWaitingIsAfterCutoff(string transition)
    {
        // Arrange
        RevisionInProgressIssue failedChecks = FailedChecksRevision();
        RevisionInProgressIssue rebaseConflict = RebaseConflictRevision();

        // Act
        DateTimeOffset failedChecksCutoff = Complete(failedChecks, transition);
        DateTimeOffset rebaseConflictCutoff = Complete(rebaseConflict, transition);

        // Assert
        failedChecksCutoff.ShouldSatisfyAllConditions(
            () => failedChecksCutoff.ShouldBeLessThan(CommentWhileWaitingAt),
            () => rebaseConflictCutoff.ShouldBeLessThan(CommentWhileWaitingAt));
    }

    [Theory]
    [MemberData(nameof(Transitions))]
    public void WhenNonFeedbackTrigger_CommentPostedDuringRunIsAfterCutoff(string transition)
    {
        // Arrange
        RevisionInProgressIssue failedChecks = FailedChecksRevision();
        RevisionInProgressIssue rebaseConflict = RebaseConflictRevision();

        // Act
        DateTimeOffset failedChecksCutoff = Complete(failedChecks, transition);
        DateTimeOffset rebaseConflictCutoff = Complete(rebaseConflict, transition);

        // Assert
        failedChecksCutoff.ShouldSatisfyAllConditions(
            () => failedChecksCutoff.ShouldBeLessThan(CommentDuringRunAt),
            () => rebaseConflictCutoff.ShouldBeLessThan(CommentDuringRunAt));
    }

    [Theory]
    [MemberData(nameof(Transitions))]
    public void WhenReviewFeedbackTrigger_CutoffIsNewestConsumedCommentAt(string transition)
    {
        // Arrange
        RevisionInProgressIssue revisionInProgress = new IssueBuilder()
            .WithNewestCommentAt(NewestConsumedCommentAt)
            .RevisionInProgress();

        // Act
        DateTimeOffset cutoff = Complete(revisionInProgress, transition);

        // Assert
        cutoff.ShouldBe(NewestConsumedCommentAt);
    }

    [Theory]
    [MemberData(nameof(Transitions))]
    public void WhenReviewFeedbackTriggerWithoutConsumedTimestamp_CutoffIsRunStartedAt(string transition)
    {
        // Arrange
        RevisionInProgressIssue revisionInProgress = new IssueBuilder().RevisionInProgress();

        // Act
        DateTimeOffset cutoff = Complete(revisionInProgress, transition);

        // Assert
        cutoff.ShouldBe(RunStartedAt);
    }

    [Fact]
    public void WhenFixRunEndsAndIssueReturnsToReview_ReviewReadsCommentsPostedWhileChecksWerePending()
    {
        // Arrange
        ChecksPendingIssue checksPending = new IssueBuilder().WithFeedbackCutoffAt(PriorCutoffAt).ChecksPending();
        RevisionInProgressIssue fixRun = checksPending
            .FixChecks([new FailingCheck("ci/build", "failure", "https://github.com/owner/repo/actions/runs/1")], DateTimeOffset.UtcNow)
            .Claim(WorkerRunId.New(), RunStartedAt);

        // Act
        ReviewIssue review = fixRun
            .MarkRebasePending(RunStartedAt, DateTimeOffset.UtcNow)
            .MarkChecksPending(new RebaseOutcome.UpToDate(), DateTimeOffset.UtcNow)
            .ToReviewMarkedReady(new ChecksOutcome.Passed(), "0a1b2c3d", DateTimeOffset.UtcNow);

        // Assert
        review.FeedbackCutoffAt.ShouldSatisfyAllConditions(
            () => review.FeedbackCutoffAt.ShouldBe(PriorCutoffAt),
            () => review.FeedbackCutoffAt.ShouldBeLessThan(CommentWhileWaitingAt));
    }

    private static RevisionInProgressIssue FailedChecksRevision()
    {
        RevisionInProgressIssue revisionInProgress = new IssueBuilder()
            .WithFeedbackCutoffAt(PriorCutoffAt)
            .ChecksPending()
            .FixChecks([new FailingCheck("ci/build", "failure", "https://github.com/owner/repo/actions/runs/1")], DateTimeOffset.UtcNow)
            .Claim(WorkerRunId.New(), DateTimeOffset.UtcNow);
        revisionInProgress.Trigger.ShouldBeOfType<RevisionTrigger.FailedChecks>();
        return revisionInProgress;
    }

    private static RevisionInProgressIssue RebaseConflictRevision()
    {
        RevisionInProgressIssue revisionInProgress = new IssueBuilder()
            .WithFeedbackCutoffAt(PriorCutoffAt)
            .RebasePending()
            .ResolveConflict(DateTimeOffset.UtcNow)
            .Claim(WorkerRunId.New(), DateTimeOffset.UtcNow);
        revisionInProgress.Trigger.ShouldBeOfType<RevisionTrigger.RebaseConflict>();
        return revisionInProgress;
    }

    private static DateTimeOffset Complete(RevisionInProgressIssue revisionInProgress, string transition) =>
        transition switch
        {
            nameof(RevisionInProgressIssue.MarkRebasePending) => revisionInProgress.MarkRebasePending(RunStartedAt,
            DateTimeOffset.UtcNow).FeedbackCutoffAt,
            nameof(RevisionInProgressIssue.MarkUnchangedRebasePending) =>
                revisionInProgress.MarkUnchangedRebasePending(RunStartedAt, DateTimeOffset.UtcNow).FeedbackCutoffAt,
            _ => throw new ArgumentOutOfRangeException(nameof(transition), transition, null),
        };
}
