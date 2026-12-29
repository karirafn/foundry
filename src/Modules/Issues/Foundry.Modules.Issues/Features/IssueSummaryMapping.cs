using Foundry.Modules.Improvement.Contracts.Queries;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Modules.Workers.Contracts;

namespace Foundry.Modules.Issues.Features;

internal sealed record PostmortemStatuses(
    bool SelfImprovementEnabled,
    IReadOnlyDictionary<Guid, PostmortemStatusInfo> Records,
    DateTimeOffset Now);

internal static class IssueSummaryMapping
{
    internal static bool PublishesCommits(Issue issue) => issue is InProgressIssue or RevisionInProgressIssue;

    // The board reads a non-null publish phase as "no longer running", so a starting run leaves it null.
    internal static string? PublishPhaseName(
        Issue issue,
        IReadOnlyDictionary<Guid, WorkerRunPhase> runPhases)
    {
        if (!PublishesCommits(issue) || !runPhases.TryGetValue(issue.Id.Value, out WorkerRunPhase phase))
        {
            return null;
        }

        return phase switch
        {
            WorkerRunPhase.Publishing => IssueSummary.PublishingPhase,
            WorkerRunPhase.Retrying => IssueSummary.RetryingPhase,
            WorkerRunPhase.Held => IssueSummary.HeldPhase,
            _ => null,
        };
    }

    internal static RunStats MapRunStats(RunAggregate aggregate) =>
        new(
            RunCount: aggregate.RunCount,
            DurationMs: aggregate.DurationMs,
            NumTurns: aggregate.NumTurns,
            TotalCostUsd: aggregate.TotalCostUsd,
            InputTokens: aggregate.InputTokens,
            OutputTokens: aggregate.OutputTokens);

    internal static IssueSummary ToSummary(
        Issue issue,
        RepositoryDisplayInfo? displayInfo,
        string? eligibilityStatus,
        IReadOnlyDictionary<Guid, RunAggregate> runAggregates,
        IReadOnlyDictionary<Guid, WorkerRunPhase> runPhases,
        IReadOnlySet<(MonitoredRepositoryId RepositoryId, int IssueNumber)> catchUpWaiting,
        IReadOnlyDictionary<(MonitoredRepositoryId RepositoryId, int IssueNumber), int> conflictWaits,
        IReadOnlyDictionary<MonitoredRepositoryId, RepositoryLifecycleSettings> lifecycleSettings,
        PostmortemStatuses postmortems,
        IReadOnlySet<Guid> slotHolders)
    {
        RebaseOutcome? rebaseOutcome = GetRebaseOutcome(issue);
        MergeOutcome? mergeOutcome = GetMergeOutcome(issue);
        ReviewOutcome? reviewOutcome = (issue as ReviewIssue)?.ReviewOutcome;
        string? publishPhase = PublishPhaseName(issue, runPhases);
        bool waitsToCatchUp = catchUpWaiting.Contains((issue.MonitoredRepositoryId, issue.IssueNumber));
        PostmortemStatusInfo? latestPostmortem = postmortems.Records.GetValueOrDefault(issue.Id.Value);
        PostmortemStatusInfo? postmortem = IssueLifecyclePath.CurrentPostmortem(issue, latestPostmortem);
        IReadOnlyList<LifecyclePathStep> lifecycle = IssueLifecyclePath.For(
            issue,
            runPhases.TryGetValue(issue.Id.Value, out WorkerRunPhase runPhase) ? runPhase : null,
            waitsToCatchUp,
            lifecycleSettings.GetValueOrDefault(issue.MonitoredRepositoryId) ?? RepositoryLifecycleSettings.Default,
            postmortems.SelfImprovementEnabled,
            postmortem);

        return new IssueSummary(
            Id: issue.Id.Value,
            IssueNumber: issue.IssueNumber,
            Title: issue.Title,
            State: GetStateDiscriminator(issue),
            RepositorySlug: displayInfo?.Slug ?? string.Empty,
            DetectedAt: issue.DetectedAt,
            Url: issue.Url.Value.ToString(),
            FailureClassification: GetFailureCategory(issue),
            RepositoryEligibilityStatus: eligibilityStatus,
            RunStats: runAggregates.TryGetValue(issue.Id.Value, out RunAggregate? aggregate)
                ? MapRunStats(aggregate)
                : null,
            Stage: StageName(issue.Stage),
            NeedsAction: issue.NeedsAction,
            AwaitsDispatch: issue.AwaitsDispatch,
            RepositoryId: issue.MonitoredRepositoryId.Value,
            WaitsOnBlockers: issue.WaitsOnBlockers,
            EnteredStateAt: issue.EnteredStateAt,
            ChecksOutcome: GetChecksOutcomeDiscriminator(issue),
            PullRequestUrl: issue.LinkedPullRequestUrl,
            RebaseOutcome: rebaseOutcome?.Discriminator,
            RebaseSkippedReason: (rebaseOutcome as RebaseOutcome.Skipped)?.Reason,
            MergeOutcome: mergeOutcome?.Discriminator,
            MergeSkippedReason: (mergeOutcome as MergeOutcome.Skipped)?.Reason,
            ProviderType: displayInfo?.ProviderType,
            RevisionTriggerKind: GetRevisionTriggerKind(issue),
            PublishPhase: publishPhase,
            RunKind: RunKindName(issue.RunKind),
            ReviewOutcome: reviewOutcome?.Discriminator,
            ReviewSkippedReason: (reviewOutcome as ReviewOutcome.Skipped)?.Reason,
            Round: issue.Round,
            Lifecycle: lifecycle.Select(ToStepInfo).ToList(),
            QuestionPostStatus: QuestionPostStatusName(issue),
            QuestionCommentUrl: ((issue as AwaitingInputIssue)?.QuestionPost as QuestionPost.Posted)?.CommentUrl,
            PostmortemSkippedReason: postmortem?.SkippedReason,
            PostmortemFailureCategory: postmortem?.FailureCategory,
            StartedAt: issue.StartedAt,
            HoldsSlot: slotHolders.Contains(issue.Id.Value),
            PullRequestMerged: (issue as CompletedIssue)?.PullRequestMerged,
            BlockedBy: IssueStateDetailsMapping.BlockersOf(issue)?.Select(blocker => blocker.IssueNumber).ToList() ?? [],
            AwaitsPostmortem: IssueLifecyclePath.AwaitsPostmortem(issue, latestPostmortem, postmortems.Now),
            ConflictWaitsFor: conflictWaits.TryGetValue((issue.MonitoredRepositoryId, issue.IssueNumber), out int holder)
                ? holder
                : null,
            PullRequestMarkedReady: issue.IsPullRequestMarkedReady,
            FailingCheckNames: GetFailingCheckNames(issue));
    }

    internal static string? QuestionPostStatusName(Issue issue) =>
        (issue as AwaitingInputIssue)?.QuestionPost switch
        {
            null => null,
            QuestionPost.Posted => IssueSummary.QuestionPostPosted,
            QuestionPost.Failed => IssueSummary.QuestionPostFailed,
            _ => IssueSummary.QuestionPostPending,
        };

    internal static LifecycleStepInfo ToStepInfo(LifecyclePathStep step) =>
        new(
            IssueLifecycleStepTokens.ToToken(step.Step),
            LifecycleActorName(step.Actor),
            LifecycleStatusName(step.Status),
            step.Phase is { } phase ? LifecyclePhaseName(phase) : null);

    internal static string LifecycleActorName(LifecycleActor actor) =>
        actor switch
        {
            LifecycleActor.Claude => LifecycleStepInfo.ClaudeActor,
            LifecycleActor.Code => LifecycleStepInfo.CodeActor,
            LifecycleActor.Person => LifecycleStepInfo.PersonActor,
            _ => throw new InvalidOperationException($"Unknown lifecycle actor: {actor}"),
        };

    internal static string LifecycleStatusName(LifecycleStepStatus status) =>
        status switch
        {
            LifecycleStepStatus.Done => LifecycleStepInfo.DoneStatus,
            LifecycleStepStatus.Current => LifecycleStepInfo.CurrentStatus,
            LifecycleStepStatus.Upcoming => LifecycleStepInfo.UpcomingStatus,
            LifecycleStepStatus.Off => LifecycleStepInfo.OffStatus,
            LifecycleStepStatus.Skipped => LifecycleStepInfo.SkippedStatus,
            _ => throw new InvalidOperationException($"Unknown lifecycle step status: {status}"),
        };

    internal static string LifecyclePhaseName(LifecyclePhase phase) =>
        phase switch
        {
            LifecyclePhase.Waiting => LifecycleStepInfo.WaitingPhase,
            LifecyclePhase.Preparing => LifecycleStepInfo.PreparingPhase,
            LifecyclePhase.Running => LifecycleStepInfo.RunningPhase,
            LifecyclePhase.NeedsYou => LifecycleStepInfo.NeedsYouPhase,
            LifecyclePhase.Failed => LifecycleStepInfo.FailedPhase,
            LifecyclePhase.Retrying => LifecycleStepInfo.RetryingPhase,
            _ => throw new InvalidOperationException($"Unknown lifecycle phase: {phase}"),
        };

    internal static string StageName(IssueStage stage) =>
        stage switch
        {
            IssueStage.Triage => IssueSummary.TriageStage,
            IssueStage.Implement => IssueSummary.ImplementStage,
            IssueStage.Review => IssueSummary.ReviewStage,
            IssueStage.Merge => IssueSummary.MergeStage,
            IssueStage.Done => IssueSummary.DoneStage,
            _ => throw new InvalidOperationException($"Unknown issue stage: {stage}"),
        };

    internal static string? RunKindName(RunKind? runKind) =>
        runKind switch
        {
            RunKind.Triage => IssueSummary.TriageRunKind,
            RunKind.Fresh => IssueSummary.FreshRunKind,
            RunKind.Continuation => IssueSummary.ContinuationRunKind,
            RunKind.ReviewFix => IssueSummary.ReviewFixRunKind,
            RunKind.ChecksFix => IssueSummary.ChecksFixRunKind,
            RunKind.ConflictFix => IssueSummary.ConflictFixRunKind,
            RunKind.InputResume => IssueSummary.InputResumeRunKind,
            RunKind.Review => IssueSummary.ReviewRunKind,
            RunKind.FindingsFix => IssueSummary.FindingsFixRunKind,
            null => null,
            _ => throw new InvalidOperationException($"Unknown run kind: {runKind}"),
        };

    internal static string? GetFailureCategory(Issue issue) =>
        issue switch
        {
            FailedIssue failed => failed.FailureCategory.Value,
            ContinuableFailedIssue continuableFailed => continuableFailed.FailureCategory.Value,
            RevisionFailedIssue revisionFailed => revisionFailed.FailureCategory.Value,
            TriageFailedIssue triageFailed => triageFailed.FailureCategory.Value,
            ReviewFailedIssue reviewFailed => reviewFailed.FailureCategory.Value,
            _ => null,
        };

    internal static string? GetRevisionTriggerKind(Issue issue) =>
        issue switch
        {
            RevisionQueuedIssue revisionQueued => revisionQueued.Trigger.Discriminator,
            RevisionInProgressIssue revisionInProgress => revisionInProgress.Trigger.Discriminator,
            RevisionFailedIssue revisionFailed => revisionFailed.Trigger.Discriminator,
            RevisionBlockedIssue revisionBlocked => revisionBlocked.Trigger.Discriminator,
            _ => null,
        };

    internal static string? GetChecksOutcomeDiscriminator(Issue issue) =>
        issue switch
        {
            ReviewIssue review => review.ChecksOutcome.Discriminator,
            _ => null,
        };

    internal static IReadOnlyList<string>? GetFailingCheckNames(Issue issue) =>
        issue is ReviewIssue review
            ? IssueStateDetailsMapping.FailingChecksOf(review.ChecksOutcome)?.Select(check => check.Name).Distinct().ToList()
            : null;

    internal static RebaseOutcome? GetRebaseOutcome(Issue issue) =>
        issue switch
        {
            ReviewIssue review => review.RebaseOutcome,
            ChecksPendingIssue checksPending => checksPending.RebaseOutcome,
            MergePendingIssue mergePending => mergePending.RebaseOutcome,
            _ => null,
        };

    internal static MergeOutcome? GetMergeOutcome(Issue issue) =>
        issue switch
        {
            ReviewIssue review => review.MergeOutcome,
            _ => null,
        };

    internal static string GetStateDiscriminator(Issue issue) =>
        issue switch
        {
            DetectedIssue => "detected",
            FreshQueuedIssue => "queued",
            BlockedIssue => "blocked",
            TriageBlockedIssue => "triage_blocked",
            InProgressIssue => "in_progress",
            ReviewIssue => "review",
            UnchangedIssue => "unchanged",
            FailedIssue => "failed",
            ContinuableFailedIssue => "continuable_failed",
            ContinuationQueuedIssue => "continuation_queued",
            CompletedIssue => "completed",
            RevisionQueuedIssue => "revision_queued",
            RevisionInProgressIssue => "revision_in_progress",
            RevisionFailedIssue => "revision_failed",
            ChecksPendingIssue => "checks_pending",
            RebasePendingIssue => "rebase_pending",
            MergePendingIssue => "merge_pending",
            MarkReadyPendingIssue => "mark_ready_pending",
            AwaitingInputIssue => "awaiting_input",
            TriageQueuedIssue => "triage_queued",
            TriageInProgressIssue => "triage_in_progress",
            TriageFailedIssue => "triage_failed",
            PublishFailedIssue => "publish_failed",
            PublishBlockedIssue => "publish_blocked",
            BranchDivergedIssue => "branch_diverged",
            ReviewQueuedIssue => "review_queued",
            ReviewInProgressIssue => "review_in_progress",
            ReviewFailedIssue => "review_failed",
            RevisionBlockedIssue => "revision_blocked",
            ContinuationBlockedIssue => "continuation_blocked",
            _ => throw new InvalidOperationException($"Unknown issue type: {issue.GetType().Name}")
        };
}
