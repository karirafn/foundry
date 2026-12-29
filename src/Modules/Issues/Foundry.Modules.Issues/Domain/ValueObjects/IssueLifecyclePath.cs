using Foundry.Modules.Improvement.Contracts.Queries;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Modules.Workers.Contracts;

namespace Foundry.Modules.Issues.Domain.ValueObjects;

/// <summary>One step on an issue's lifecycle path; <paramref name="Phase"/> is set only on a current step.</summary>
public sealed record LifecyclePathStep(
    IssueLifecycleStep Step,
    LifecycleActor Actor,
    LifecycleStepStatus Status,
    LifecyclePhase? Phase);

/// <summary>
/// Builds an issue's whole lifecycle path: every step in order, who runs it, its status and, on the current step, its
/// phase. The repository settings and <see cref="Issue.HasPersonFeedback"/> decide which steps are off or skipped. The
/// post-mortem steps after Done take their status from the Improvement module's postmortem record of the issue's
/// terminal entry, or from the Self-improvement setting while no such record exists.
/// </summary>
public static class IssueLifecyclePath
{
    private static readonly IssueLifecycleStep[] IssueSteps = Enum.GetValues<IssueLifecycleStep>()
        .Where(step => step <= IssueLifecycleStep.Done)
        .ToArray();

    /// <param name="runPhase">The phase of the issue's worker run, or <see langword="null"/> when it reports none.</param>
    /// <param name="waitsToCatchUp">True when the issue's catch-up queue entry waits for its turn (ADR 0111).</param>
    /// <param name="selfImprovementEnabled">The current Self-improvement setting.</param>
    /// <param name="postmortem">The issue's latest postmortem record, or <see langword="null"/> when it has none.</param>
    public static IReadOnlyList<LifecyclePathStep> For(
        Issue issue,
        WorkerRunPhase? runPhase,
        bool waitsToCatchUp,
        RepositoryLifecycleSettings settings,
        bool selfImprovementEnabled,
        PostmortemStatusInfo? postmortem)
    {
        ArgumentNullException.ThrowIfNull(issue);

        return Build(
            CurrentStep(issue, runPhase),
            CurrentPhase(issue, runPhase, waitsToCatchUp),
            issue.HasPersonFeedback,
            settings,
            selfImprovementEnabled,
            CurrentPostmortem(issue, postmortem));
    }

    /// <summary>
    /// <paramref name="postmortem"/> when it is the record of <paramref name="issue"/>'s current terminal entry, and
    /// <see langword="null"/> for a record an earlier entry left behind before the issue was reopened.
    /// </summary>
    public static PostmortemStatusInfo? CurrentPostmortem(Issue issue, PostmortemStatusInfo? postmortem)
    {
        ArgumentNullException.ThrowIfNull(issue);

        return CurrentPostmortem(issue.EnteredStateAt, postmortem);
    }

    private static PostmortemStatusInfo? CurrentPostmortem(DateTimeOffset enteredStateAt, PostmortemStatusInfo? postmortem) =>
        postmortem is not null && postmortem.FinishedAt >= enteredStateAt ? postmortem : null;

    /// <summary>
    /// How long a completed issue with no postmortem record for its current terminal entry still counts as awaiting
    /// one. The record is written when the outbox relay delivers <c>IssueFinished</c>; the window covers a delivery on
    /// the first tick or a first retry (5 s later). A later retry, up to about 20 minutes under the relay's backoff,
    /// still writes the record, and from then on the issue shows as awaiting or holding its postmortem.
    /// </summary>
    public static readonly TimeSpan PostmortemDecisionWindow = TimeSpan.FromMinutes(1);

    /// <summary>
    /// True for a completed issue whose current terminal entry's postmortem is <c>requested</c>, <c>claimed</c> or
    /// <c>running</c>, or has no record yet while the issue entered <c>completed</c> less than
    /// <see cref="PostmortemDecisionWindow"/> before <paramref name="now"/>; false for every other issue.
    /// </summary>
    /// <param name="postmortem">The issue's latest postmortem record, or <see langword="null"/> when it has none.</param>
    public static bool AwaitsPostmortem(Issue issue, PostmortemStatusInfo? postmortem, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(issue);

        return issue is CompletedIssue && CompletedIssueAwaitsPostmortem(issue.EnteredStateAt, postmortem, now);
    }

    /// <summary>
    /// <see cref="AwaitsPostmortem(Issue, PostmortemStatusInfo?, DateTimeOffset)"/> for a completed issue known only by
    /// when it entered <c>completed</c>, so a list can pick the awaiting issues before it loads them.
    /// </summary>
    public static bool CompletedIssueAwaitsPostmortem(
        DateTimeOffset completedAt,
        PostmortemStatusInfo? postmortem,
        DateTimeOffset now) =>
        CurrentPostmortem(completedAt, postmortem)?.Status switch
        {
            null => now - completedAt < PostmortemDecisionWindow,
            PostmortemStatusTokens.Requested or PostmortemStatusTokens.Claimed or PostmortemStatusTokens.Running => true,
            _ => false,
        };

    /// <param name="postmortem">The record of the issue's current terminal entry, or <see langword="null"/>.</param>
    public static IReadOnlyList<LifecyclePathStep> Build(
        IssueLifecycleStep current,
        LifecyclePhase? phase,
        bool hasPersonFeedback,
        RepositoryLifecycleSettings settings,
        bool selfImprovementEnabled,
        PostmortemStatusInfo? postmortem)
    {
        ArgumentNullException.ThrowIfNull(settings);

        IEnumerable<LifecyclePathStep> issueSteps = IssueSteps
            .Select(step =>
            {
                LifecycleStepStatus status = StatusOf(step, current, hasPersonFeedback, settings);
                return new LifecyclePathStep(
                    step,
                    ActorOf(step),
                    status,
                    status == LifecycleStepStatus.Current ? phase : null);
            });

        return [.. issueSteps, .. PostmortemSteps(selfImprovementEnabled, postmortem)];
    }

    // A recorded status wins over the current setting: a post-mortem that ran stays done after the switch is turned
    // off, and one queued while it is off waits for it to be turned on again.
    private static IEnumerable<LifecyclePathStep> PostmortemSteps(
        bool selfImprovementEnabled,
        PostmortemStatusInfo? postmortem)
    {
        ((LifecycleStepStatus Status, LifecyclePhase? Phase) queued, (LifecycleStepStatus Status, LifecyclePhase? Phase) run) =
            postmortem?.Status switch
            {
                null when selfImprovementEnabled => (Plain(LifecycleStepStatus.Upcoming), Plain(LifecycleStepStatus.Upcoming)),
                null => (Plain(LifecycleStepStatus.Off), Plain(LifecycleStepStatus.Off)),
                PostmortemStatusTokens.Skipped => (Plain(LifecycleStepStatus.Skipped), Plain(LifecycleStepStatus.Skipped)),
                PostmortemStatusTokens.Requested => (Current(LifecyclePhase.Waiting), Plain(LifecycleStepStatus.Upcoming)),
                PostmortemStatusTokens.Claimed => (Plain(LifecycleStepStatus.Done), Current(LifecyclePhase.Preparing)),
                PostmortemStatusTokens.Running => (Plain(LifecycleStepStatus.Done), Current(LifecyclePhase.Running)),
                PostmortemStatusTokens.Completed => (Plain(LifecycleStepStatus.Done), Plain(LifecycleStepStatus.Done)),
                PostmortemStatusTokens.Failed => (Plain(LifecycleStepStatus.Done), Current(LifecyclePhase.Failed)),
                { } unknown => throw new InvalidOperationException($"Unknown postmortem status: {unknown}"),
            };

        yield return new LifecyclePathStep(IssueLifecycleStep.PostmortemQueued, LifecycleActor.Code, queued.Status, queued.Phase);
        yield return new LifecyclePathStep(IssueLifecycleStep.Postmortem, LifecycleActor.Claude, run.Status, run.Phase);
    }

    private static (LifecycleStepStatus, LifecyclePhase?) Plain(LifecycleStepStatus status) => (status, null);

    private static (LifecycleStepStatus, LifecyclePhase?) Current(LifecyclePhase phase) =>
        (LifecycleStepStatus.Current, phase);

    // Publishing is a phase of the run rather than of the issue, so a working issue whose run publishes sits on Publish.
    private static IssueLifecycleStep CurrentStep(Issue issue, WorkerRunPhase? runPhase) =>
        issue is InProgressIssue or RevisionInProgressIssue
            && runPhase is WorkerRunPhase.Publishing or WorkerRunPhase.Retrying or WorkerRunPhase.Held
            ? IssueLifecycleStep.Publish
            : issue.LifecycleStep;

    // A completed issue's Done step has nothing left to do, so it carries no phase.
    private static LifecyclePhase? CurrentPhase(Issue issue, WorkerRunPhase? runPhase, bool waitsToCatchUp) =>
        issue switch
        {
            CompletedIssue => null,
            InProgressIssue or RevisionInProgressIssue or TriageInProgressIssue or ReviewInProgressIssue
                when runPhase is WorkerRunPhase.Starting => LifecyclePhase.Preparing,
            InProgressIssue or RevisionInProgressIssue
                when runPhase is WorkerRunPhase.Retrying => LifecyclePhase.Retrying,
            InProgressIssue or RevisionInProgressIssue
                when runPhase is WorkerRunPhase.Held => LifecyclePhase.Waiting,
            ReviewFailedIssue => LifecyclePhase.Retrying,
            FailedIssue
                or ContinuableFailedIssue
                or RevisionFailedIssue
                or TriageFailedIssue
                or PublishFailedIssue
                or PublishBlockedIssue => LifecyclePhase.Failed,
            AwaitingInputIssue or UnchangedIssue or ReviewIssue or BranchDivergedIssue => LifecyclePhase.NeedsYou,
            MergePendingIssue when waitsToCatchUp => LifecyclePhase.Waiting,
            _ when IsWait(issue.LifecycleStep) => LifecyclePhase.Waiting,
            _ => LifecyclePhase.Running,
        };

    private static bool IsWait(IssueLifecycleStep step) =>
        step is IssueLifecycleStep.Detected
            or IssueLifecycleStep.TriageQueued
            or IssueLifecycleStep.Queued
            or IssueLifecycleStep.ReviewQueued;

    // The current step wins over off and skipped: a setting switched off while its step runs still shows it running.
    private static LifecycleStepStatus StatusOf(
        IssueLifecycleStep step,
        IssueLifecycleStep current,
        bool hasPersonFeedback,
        RepositoryLifecycleSettings settings)
    {
        if (step == current)
        {
            return LifecycleStepStatus.Current;
        }

        if (IsOff(step, settings))
        {
            return LifecycleStepStatus.Off;
        }

        if (IsSkipped(step, current, hasPersonFeedback, settings))
        {
            return LifecycleStepStatus.Skipped;
        }

        return step < current ? LifecycleStepStatus.Done : LifecycleStepStatus.Upcoming;
    }

    private static bool IsOff(IssueLifecycleStep step, RepositoryLifecycleSettings settings) =>
        step switch
        {
            IssueLifecycleStep.Rebase => !settings.RebaseAfterRun,
            IssueLifecycleStep.ReviewQueued or IssueLifecycleStep.Review => !settings.ReviewPullRequests,
            IssueLifecycleStep.Merge => !settings.MergeWhenChecksPass,
            _ => false,
        };

    // A person's feedback routes a passed verdict to Your review instead of the merge (DOMAIN.md § Has Person
    // Feedback), and an issue in Your review did not merge; with neither, a merge-on repository merges without one.
    // Marking ready is a wait the dashboard folds into Your review (ADR 0121), so it counts as Your review here.
    private static bool IsSkipped(
        IssueLifecycleStep step,
        IssueLifecycleStep current,
        bool hasPersonFeedback,
        RepositoryLifecycleSettings settings) =>
        step switch
        {
            IssueLifecycleStep.Merge => hasPersonFeedback || current is IssueLifecycleStep.YourReview or IssueLifecycleStep.MarkReady,
            IssueLifecycleStep.YourReview => current != IssueLifecycleStep.MarkReady && settings.MergeWhenChecksPass && !hasPersonFeedback,
            _ => false,
        };

    private static LifecycleActor ActorOf(IssueLifecycleStep step) =>
        step switch
        {
            IssueLifecycleStep.Triage or IssueLifecycleStep.Implement or IssueLifecycleStep.Review => LifecycleActor.Claude,
            IssueLifecycleStep.YourReview => LifecycleActor.Person,
            _ => LifecycleActor.Code,
        };
}
