namespace Foundry.Modules.Issues.Contracts;

/// <summary>
/// <paramref name="PublishPhase"/> is <c>publishing</c>, <c>retrying</c> or <c>held</c> while the issue's run publishes its commits
/// (ADR 0100), and <see langword="null"/> otherwise; it is set only for <c>in_progress</c> and
/// <c>revision_in_progress</c>.
/// <para>
/// <paramref name="Stage"/>, <paramref name="NeedsAction"/> and <paramref name="AwaitsDispatch"/> place the issue on
/// the board: the server decides, the dashboard renders. <paramref name="Stage"/> is one of <see cref="TriageStage"/>,
/// <see cref="ImplementStage"/>, <see cref="ReviewStage"/>, <see cref="MergeStage"/> or <see cref="DoneStage"/>.
/// </para>
/// <para>
/// <paramref name="RunKind"/> is the kind of worker run the issue runs next (#1059): one of <see cref="TriageRunKind"/>,
/// <see cref="FreshRunKind"/>, <see cref="ContinuationRunKind"/>, <see cref="ReviewFixRunKind"/>,
/// <see cref="ChecksFixRunKind"/>, <see cref="ConflictFixRunKind"/>, <see cref="InputResumeRunKind"/>,
/// <see cref="ReviewRunKind"/> or <see cref="FindingsFixRunKind"/>, or
/// <see langword="null"/> when the state has no run ahead.
/// </para>
/// <para>
/// <paramref name="RepositoryId"/> is the monitored repository's id: the same id as <c>RepositorySummary.Id</c> and the
/// repository settings route. <paramref name="WaitsOnBlockers"/> is true while the issue waits for its open blockers
/// to close, and <paramref name="EnteredStateAt"/> is when it entered its current state (#892).
/// </para>
/// <para>
/// <paramref name="MergeOutcome"/> is set for a <c>review</c> issue that left merge-pending without a merge:
/// <c>disabled</c> or <c>skipped</c>, with <paramref name="MergeSkippedReason"/> for <c>skipped</c> (ADR 0105).
/// <paramref name="ReviewOutcome"/> is set for a <c>review</c> issue whose review run failed open: <c>skipped</c>, with
/// <paramref name="ReviewSkippedReason"/> holding the run's failure category token (ADR 0113).
/// </para>
/// <para>
/// <paramref name="Round"/> is the issue's revision round, starting at 1: each revision trigger (review findings, a
/// person's feedback, failed checks, a rebase conflict) starts the next one.
/// </para>
/// <para>
/// <paramref name="Lifecycle"/> is the issue's whole lifecycle path, every step in order: the server decides which
/// steps are off or skipped, and the dashboard only renders it. Its current entry is the issue's current step, the
/// one source for what the issue is doing now.
/// </para>
/// <para>
/// <paramref name="QuestionPostStatus"/> is <see cref="QuestionPostPending"/>, <see cref="QuestionPostPosted"/> or
/// <see cref="QuestionPostFailed"/> for an <c>awaiting_input</c> issue and <see langword="null"/> otherwise;
/// <paramref name="QuestionCommentUrl"/> links to the posted question comment when the provider's URL form is known.
/// </para>
/// <para>
/// <paramref name="PostmortemSkippedReason"/> is why the issue's finished entry got no post-mortem (<c>no_friction</c>,
/// <c>switched_off</c>, <c>untracked</c> or <c>issue_removed</c>), and <paramref name="PostmortemFailureCategory"/> is the
/// failure category token of its failed post-mortem; each is <see langword="null"/> otherwise. The Improvement
/// module's postmortem record of the issue's current terminal entry supplies both.
/// </para>
/// <para>
/// <paramref name="StartedAt"/> is when the issue's first worker run of any kind was claimed, kept through every later
/// state, and <see langword="null"/> before its first claim.
/// </para>
/// <para>
/// <paramref name="HoldsSlot"/> is true while the issue has a worker run holding a Worker Slot, a finished issue's
/// post-mortem run included. <paramref name="PullRequestMerged"/> is whether a <c>completed</c> issue's pull request
/// was merged, and <see langword="null"/> for every other state. <paramref name="BlockedBy"/> lists the issue numbers
/// blocking a blocked issue, the same issues as the detail's <c>stateDetails.blockedBy</c>, and is empty otherwise.
/// </para>
/// <para>
/// <paramref name="AwaitsPostmortem"/> is true while a <c>completed</c> issue's post-mortem is still pending: its current
/// terminal entry's record is <c>requested</c>, <c>claimed</c> or <c>running</c>, or it has no record yet and finished
/// under a minute ago. The unfiltered board list keeps such an issue, and it is false for every active issue.
/// </para>
/// <para>
/// <paramref name="ConflictWaitsFor"/> is the issue number of the slot holder whose conflict fix a <c>review</c>
/// issue's own conflict fix waits for, the same value as the detail's <c>stateDetails.conflictWaitsFor</c>, and
/// <see langword="null"/> for every other issue.
/// </para>
/// <para>
/// <paramref name="PullRequestMarkedReady"/> is true when Foundry marked the issue's current pull request ready for
/// review (ADR 0120), so a <c>review</c> issue whose pull request is still a draft can say so.
/// </para>
/// <para>
/// <paramref name="FailingCheckNames"/> lists the distinct names of the failing checks, in stored order, for a
/// <c>review</c> issue whose <paramref name="ChecksOutcome"/> is <c>still_failing</c> or <c>infrastructure_failed</c>
/// (empty when no failing check could be identified), and is <see langword="null"/> for every other issue.
/// </para>
/// </summary>
public sealed record IssueSummary(
    Guid Id,
    int IssueNumber,
    string Title,
    string State,
    string RepositorySlug,
    DateTimeOffset DetectedAt,
    string Url,
    string? FailureClassification,
    string? RepositoryEligibilityStatus,
    RunStats? RunStats,
    string Stage,
    bool NeedsAction,
    bool AwaitsDispatch,
    Guid RepositoryId,
    bool WaitsOnBlockers,
    DateTimeOffset EnteredStateAt,
    string? ChecksOutcome = null,
    string? PullRequestUrl = null,
    string? RebaseOutcome = null,
    string? RebaseSkippedReason = null,
    string? MergeOutcome = null,
    string? MergeSkippedReason = null,
    string? ProviderType = null,
    string? RevisionTriggerKind = null,
    string? PublishPhase = null,
    string? RunKind = null,
    string? ReviewOutcome = null,
    string? ReviewSkippedReason = null,
    int Round = 1,
    IReadOnlyList<LifecycleStepInfo>? Lifecycle = null,
    string? QuestionPostStatus = null,
    string? QuestionCommentUrl = null,
    string? PostmortemSkippedReason = null,
    string? PostmortemFailureCategory = null,
    DateTimeOffset? StartedAt = null,
    bool HoldsSlot = false,
    bool? PullRequestMerged = null,
    IReadOnlyList<int>? BlockedBy = null,
    bool AwaitsPostmortem = false,
    int? ConflictWaitsFor = null,
    bool PullRequestMarkedReady = false,
    IReadOnlyList<string>? FailingCheckNames = null)
{
    public const string QuestionPostPending = "pending";
    public const string QuestionPostPosted = "posted";
    public const string QuestionPostFailed = "failed";

    public const string PublishingPhase = "publishing";
    public const string RetryingPhase = "retrying";
    public const string HeldPhase = "held";

    public const string TriageStage = "triage";
    public const string ImplementStage = "implement";
    public const string ReviewStage = "review";
    public const string MergeStage = "merge";
    public const string DoneStage = "done";

    public const string TriageRunKind = "triage";
    public const string FreshRunKind = "fresh";
    public const string ContinuationRunKind = "continuation";
    public const string ReviewFixRunKind = "review_fix";
    public const string ChecksFixRunKind = "checks_fix";
    public const string ConflictFixRunKind = "conflict_fix";
    public const string InputResumeRunKind = "input_resume";
    public const string ReviewRunKind = "review";
    public const string FindingsFixRunKind = "findings_fix";
}
