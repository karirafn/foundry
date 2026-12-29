using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;

namespace Foundry.Modules.Issues.Features;

internal static class IssueStateDetailsMapping
{
    /// <summary>
    /// Adds the run of the issue's latest review verdict (ADR 0113). It outlives the review states: during a findings
    /// fix the current run is the fix run, while the verdict that explains it belongs to the review run.
    /// </summary>
    internal static IssueStateDetails? WithLatestReview(Issue issue, IssueStateDetails? stateDetails)
    {
        if (issue.LatestReview is not { } latestReview)
        {
            return stateDetails;
        }

        IssueStateDetails details = stateDetails ?? new IssueStateDetails(
            WorkerRunId: null,
            BranchName: null,
            FeedbackCutoffAt: null,
            FailureReason: null,
            FailedAt: null,
            CompletedAt: null,
            BlockedBy: null,
            TransientRetry: null);

        return details with { ReviewRunId = latestReview.RunId.Value };
    }

    internal static string ResumeTargetName(ResumeTarget target) =>
        target switch
        {
            ResumeTarget.Revision => "revision",
            ResumeTarget.Continuation => "continuation",
            ResumeTarget.Retriage => "retriage",
            _ => "fresh",
        };

    internal static AwaitingInputDetails BuildAwaitingInputDetails(AwaitingInputIssue issue) =>
        issue.QuestionPost switch
        {
            QuestionPost.Posted posted => new AwaitingInputDetails(
                issue.Questions,
                "posted",
                posted.PostedAt,
                posted.CommentUrl,
                PostFailureReason: null,
                NextPostAttemptAt: null,
                ResumeTargetName(issue.ResumeTarget),
                issue.Reminder is QuestionReminder.Sent sent ? sent.SentAt : null,
                ReminderDueAt: null),
            QuestionPost.Failed failed => new AwaitingInputDetails(
                issue.Questions,
                "failed",
                PostedAt: null,
                CommentUrl: null,
                failed.Reason,
                failed.NextAttemptAt,
                ResumeTargetName(issue.ResumeTarget),
                ReminderSentAt: null,
                ReminderDueAt: null),
            _ => new AwaitingInputDetails(
                issue.Questions,
                "pending",
                PostedAt: null,
                CommentUrl: null,
                PostFailureReason: null,
                NextPostAttemptAt: null,
                ResumeTargetName(issue.ResumeTarget),
                ReminderSentAt: null,
                ReminderDueAt: null),
        };

    // The one source of a review's failing checks, for both the summary row's names and the detail pane's list.
    internal static IReadOnlyList<FailingCheck>? FailingChecksOf(ChecksOutcome outcome) =>
        outcome switch
        {
            ChecksOutcome.StillFailing stillFailing => stillFailing.FailingChecks,
            ChecksOutcome.InfrastructureFailed infrastructureFailed => infrastructureFailed.FailingChecks,
            _ => null,
        };

    // The one source of an issue's served blockers, for both the summary row and the detail pane: an issue lists them
    // only in a state that waits on them.
    internal static List<BlockerDetails>? BlockersOf(Issue issue)
    {
        if (issue is not (BlockedIssue or TriageBlockedIssue or RevisionBlockedIssue or ContinuationBlockedIssue))
        {
            return null;
        }

        TriageVerdict.Blocked? verdict = issue.TriageVerdict as TriageVerdict.Blocked;
        return [.. issue.BlockedBy.Select(number => new BlockerDetails(number, verdict?.ReasonFor(number)))];
    }

    internal static IssueStateDetails? BuildStateDetails(Issue issue, TransientRetryDetails? transientRetry) =>
        issue switch
        {
            BlockedIssue blocked => new IssueStateDetails(
                WorkerRunId: null,
                BranchName: null,
                FeedbackCutoffAt: null,
                FailureReason: null,
                FailedAt: null,
                CompletedAt: null,
                BlockedBy: BlockersOf(blocked),
                TransientRetry: null),

            TriageBlockedIssue triageBlocked => new IssueStateDetails(
                WorkerRunId: null,
                BranchName: null,
                FeedbackCutoffAt: null,
                FailureReason: null,
                FailedAt: null,
                CompletedAt: null,
                BlockedBy: BlockersOf(triageBlocked),
                TransientRetry: null),

            RevisionBlockedIssue revisionBlocked => new IssueStateDetails(
                WorkerRunId: null,
                BranchName: revisionBlocked.BranchName,
                FeedbackCutoffAt: null,
                FailureReason: null,
                FailedAt: null,
                CompletedAt: null,
                BlockedBy: BlockersOf(revisionBlocked),
                TransientRetry: null,
                RevisionTriggerKind: revisionBlocked.Trigger.Discriminator,
                ChecksFixAttempts: revisionBlocked.ChecksFixAttempts,
                RebaseConflictAttempts: revisionBlocked.RebaseConflictAttempts),

            ContinuationBlockedIssue continuationBlocked => new IssueStateDetails(
                WorkerRunId: null,
                BranchName: continuationBlocked.BranchName,
                FeedbackCutoffAt: null,
                FailureReason: null,
                FailedAt: null,
                CompletedAt: null,
                BlockedBy: BlockersOf(continuationBlocked),
                TransientRetry: null),

            InProgressIssue inProgress => new IssueStateDetails(
                WorkerRunId: inProgress.WorkerRunId.Value,
                BranchName: null,
                FeedbackCutoffAt: null,
                FailureReason: null,
                FailedAt: null,
                CompletedAt: null,
                BlockedBy: null,
                TransientRetry: null),

            ReviewIssue review => new IssueStateDetails(
                WorkerRunId: review.WorkerRunId.Value,
                BranchName: review.BranchName,
                FeedbackCutoffAt: review.FeedbackCutoffAt,
                FailureReason: null,
                FailedAt: null,
                CompletedAt: null,
                BlockedBy: null,
                TransientRetry: null,
                ChecksOutcome: review.ChecksOutcome.Discriminator,
                FailingChecks: FailingChecksOf(review.ChecksOutcome),
                RebaseOutcome: review.RebaseOutcome?.Discriminator,
                RebaseSkippedReason: (review.RebaseOutcome as RebaseOutcome.Skipped)?.Reason,
                MergeOutcome: review.MergeOutcome?.Discriminator,
                MergeSkippedReason: (review.MergeOutcome as MergeOutcome.Skipped)?.Reason,
                ReviewOutcome: review.ReviewOutcome?.Discriminator,
                ReviewSkippedReason: (review.ReviewOutcome as ReviewOutcome.Skipped)?.Reason,
                VerifiedHeadSha: review.VerifiedHeadSha),

            UnchangedIssue unchanged => new IssueStateDetails(
                WorkerRunId: unchanged.WorkerRunId.Value,
                BranchName: null,
                FeedbackCutoffAt: null,
                FailureReason: null,
                FailedAt: null,
                CompletedAt: null,
                BlockedBy: null,
                TransientRetry: null),

            FailedIssue failed => new IssueStateDetails(
                WorkerRunId: failed.WorkerRunId.Value,
                BranchName: null,
                FeedbackCutoffAt: null,
                FailureReason: failed.FailureReason,
                FailedAt: failed.FailedAt,
                CompletedAt: null,
                BlockedBy: null,
                TransientRetry: transientRetry),

            CompletedIssue completed => new IssueStateDetails(
                WorkerRunId: null,
                BranchName: completed.BranchName,
                FeedbackCutoffAt: null,
                FailureReason: null,
                FailedAt: null,
                CompletedAt: completed.CompletedAt,
                BlockedBy: null,
                TransientRetry: null),

            RevisionQueuedIssue revisionQueued => new IssueStateDetails(
                WorkerRunId: null,
                BranchName: revisionQueued.BranchName,
                FeedbackCutoffAt: null,
                FailureReason: null,
                FailedAt: null,
                CompletedAt: null,
                BlockedBy: null,
                TransientRetry: null,
                RevisionTriggerKind: revisionQueued.Trigger.Discriminator,
                ChecksFixAttempts: revisionQueued.ChecksFixAttempts,
                RebaseConflictAttempts: revisionQueued.RebaseConflictAttempts),

            RevisionInProgressIssue revisionInProgress => new IssueStateDetails(
                WorkerRunId: revisionInProgress.WorkerRunId.Value,
                BranchName: revisionInProgress.BranchName,
                FeedbackCutoffAt: null,
                FailureReason: null,
                FailedAt: null,
                CompletedAt: null,
                BlockedBy: null,
                TransientRetry: null,
                RevisionTriggerKind: revisionInProgress.Trigger.Discriminator,
                ChecksFixAttempts: revisionInProgress.ChecksFixAttempts,
                RebaseConflictAttempts: revisionInProgress.RebaseConflictAttempts),

            RevisionFailedIssue revisionFailed => new IssueStateDetails(
                WorkerRunId: revisionFailed.WorkerRunId.Value,
                BranchName: revisionFailed.BranchName,
                FeedbackCutoffAt: null,
                FailureReason: revisionFailed.FailureReason,
                FailedAt: revisionFailed.FailedAt,
                CompletedAt: null,
                BlockedBy: null,
                TransientRetry: transientRetry,
                RevisionTriggerKind: revisionFailed.Trigger.Discriminator,
                ChecksFixAttempts: revisionFailed.ChecksFixAttempts,
                RebaseConflictAttempts: revisionFailed.RebaseConflictAttempts),

            ContinuableFailedIssue continuableFailed => new IssueStateDetails(
                WorkerRunId: continuableFailed.WorkerRunId?.Value,
                BranchName: continuableFailed.BranchName,
                FeedbackCutoffAt: null,
                FailureReason: continuableFailed.FailureReason,
                FailedAt: continuableFailed.FailedAt,
                CompletedAt: null,
                BlockedBy: null,
                TransientRetry: transientRetry),

            ContinuationQueuedIssue continuationQueued => new IssueStateDetails(
                WorkerRunId: null,
                BranchName: continuationQueued.BranchName,
                FeedbackCutoffAt: null,
                FailureReason: null,
                FailedAt: null,
                CompletedAt: null,
                BlockedBy: null,
                TransientRetry: null),

            ChecksPendingIssue checksPending => new IssueStateDetails(
                WorkerRunId: checksPending.WorkerRunId.Value,
                BranchName: checksPending.BranchName,
                FeedbackCutoffAt: checksPending.FeedbackCutoffAt,
                FailureReason: null,
                FailedAt: null,
                CompletedAt: null,
                BlockedBy: null,
                TransientRetry: null,
                RebaseOutcome: checksPending.RebaseOutcome?.Discriminator,
                RebaseSkippedReason: (checksPending.RebaseOutcome as RebaseOutcome.Skipped)?.Reason,
                ChecksPendingReason: checksPending.Reason.Discriminator,
                BeforeReadyRounds: checksPending.Reason is ChecksPendingReason.BeforeReady
                    ? checksPending.BeforeReadyRounds
                    : null,
                BeforeReadyRoundLimit: checksPending.Reason is ChecksPendingReason.BeforeReady
                    ? Issue.MaxBeforeReadyRounds
                    : null),

            RebasePendingIssue rebasePending => new IssueStateDetails(
                WorkerRunId: rebasePending.WorkerRunId.Value,
                BranchName: rebasePending.BranchName,
                FeedbackCutoffAt: rebasePending.FeedbackCutoffAt,
                FailureReason: null,
                FailedAt: null,
                CompletedAt: null,
                BlockedBy: null,
                TransientRetry: null,
                RebasePendingReason: rebasePending.Reason.Discriminator,
                BeforeReadyRounds: rebasePending.Reason is RebasePendingReason.BeforeReady
                    ? rebasePending.BeforeReadyRounds
                    : null,
                BeforeReadyRoundLimit: rebasePending.Reason is RebasePendingReason.BeforeReady
                    ? Issue.MaxBeforeReadyRounds
                    : null),

            MergePendingIssue mergePending => new IssueStateDetails(
                WorkerRunId: mergePending.WorkerRunId.Value,
                BranchName: mergePending.BranchName,
                FeedbackCutoffAt: mergePending.FeedbackCutoffAt,
                FailureReason: null,
                FailedAt: null,
                CompletedAt: null,
                BlockedBy: null,
                TransientRetry: null,
                ChecksOutcome: mergePending.ChecksOutcome.Discriminator,
                RebaseOutcome: mergePending.RebaseOutcome?.Discriminator,
                RebaseSkippedReason: (mergePending.RebaseOutcome as RebaseOutcome.Skipped)?.Reason),

            TriageInProgressIssue triageInProgress => new IssueStateDetails(
                WorkerRunId: triageInProgress.WorkerRunId.Value,
                BranchName: null,
                FeedbackCutoffAt: null,
                FailureReason: null,
                FailedAt: null,
                CompletedAt: null,
                BlockedBy: null,
                TransientRetry: null),

            TriageFailedIssue triageFailed => new IssueStateDetails(
                WorkerRunId: triageFailed.WorkerRunId.Value,
                BranchName: null,
                FeedbackCutoffAt: null,
                FailureReason: triageFailed.FailureReason,
                FailedAt: triageFailed.FailedAt,
                CompletedAt: null,
                BlockedBy: null,
                TransientRetry: transientRetry),

            AwaitingInputIssue awaitingInput => new IssueStateDetails(
                WorkerRunId: awaitingInput.WorkerRunId.Value,
                BranchName: awaitingInput.ResumeTarget switch
                {
                    ResumeTarget.Revision revision => revision.BranchName,
                    ResumeTarget.Continuation continuation => continuation.BranchName,
                    _ => null,
                },
                FeedbackCutoffAt: null,
                FailureReason: null,
                FailedAt: null,
                CompletedAt: null,
                BlockedBy: null,
                TransientRetry: null,
                AwaitingInput: BuildAwaitingInputDetails(awaitingInput)),

            PublishFailedIssue publishFailed => new IssueStateDetails(
                WorkerRunId: publishFailed.WorkerRunId.Value,
                BranchName: publishFailed.BranchName,
                FeedbackCutoffAt: null,
                FailureReason: publishFailed.FailureReason,
                FailedAt: publishFailed.FailedAt,
                CompletedAt: null,
                BlockedBy: null,
                TransientRetry: null,
                RevisionTriggerKind: publishFailed.Trigger?.Discriminator,
                ChecksFixAttempts: publishFailed.IsRevision ? publishFailed.ChecksFixAttempts : null,
                RebaseConflictAttempts: publishFailed.IsRevision ? publishFailed.RebaseConflictAttempts : null),

            PublishBlockedIssue blocked => new IssueStateDetails(
                WorkerRunId: blocked.WorkerRunId.Value,
                BranchName: blocked.BranchName,
                FeedbackCutoffAt: null,
                FailureReason: null,
                FailedAt: null,
                CompletedAt: null,
                BlockedBy: null,
                TransientRetry: null,
                RevisionTriggerKind: blocked.Trigger?.Discriminator,
                ChecksFixAttempts: blocked.IsRevision ? blocked.ChecksFixAttempts : null,
                RebaseConflictAttempts: blocked.IsRevision ? blocked.RebaseConflictAttempts : null),

            BranchDivergedIssue diverged => new IssueStateDetails(
                WorkerRunId: diverged.WorkerRunId.Value,
                BranchName: diverged.BranchName,
                FeedbackCutoffAt: null,
                FailureReason: null,
                FailedAt: null,
                CompletedAt: null,
                BlockedBy: null,
                TransientRetry: null,
                BranchUrl: ProviderWebUrl.Branch(diverged.Url, diverged.BranchName),
                SideBranchName: diverged.SideBranchName,
                SideBranchUrl: ProviderWebUrl.Branch(diverged.Url, diverged.SideBranchName),
                DivergenceReason: BranchDivergenceReasonTokens.ToToken(diverged.DivergenceReason)),

            ReviewFailedIssue reviewFailed => new IssueStateDetails(
                WorkerRunId: reviewFailed.WorkerRunId.Value,
                BranchName: reviewFailed.BranchName,
                FeedbackCutoffAt: reviewFailed.FeedbackCutoffAt,
                FailureReason: reviewFailed.FailureReason,
                FailedAt: reviewFailed.FailedAt,
                CompletedAt: null,
                BlockedBy: null,
                TransientRetry: transientRetry,
                ChecksOutcome: reviewFailed.ChecksOutcome.Discriminator),

            IReviewStepState reviewStep => new IssueStateDetails(
                WorkerRunId: reviewStep.WorkerRunId.Value,
                BranchName: reviewStep.BranchName,
                FeedbackCutoffAt: reviewStep.FeedbackCutoffAt,
                FailureReason: null,
                FailedAt: null,
                CompletedAt: null,
                BlockedBy: null,
                TransientRetry: null,
                ChecksOutcome: reviewStep.ChecksOutcome.Discriminator),

            _ => null
        };
}
