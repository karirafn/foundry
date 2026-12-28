using System.Text.Json.Serialization;

using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;

namespace Foundry.Modules.Issues.Contracts;

/// <summary>
/// One issue in full. <paramref name="RunKind"/> is the kind of run the issue is queued for or running (an
/// <see cref="IssueSummary"/> run kind), and <see langword="null"/> when none is; while a run publishes, it is that run's kind.
/// <paramref name="ImplementDemand"/> and <paramref name="DemandReason"/> are <see langword="null"/> unless the issue holds a
/// ready triage verdict, so no demand is shown that triage never judged; <paramref name="DemandReason"/> is also
/// <see langword="null"/> for a ready verdict that predates the reason. <paramref name="Summary"/> is the issue as the
/// board lists it, so a page opened without the board's lists still has its lifecycle and pull request.
/// <paramref name="RevertedFileOffers"/> are the files the Diff gate reverted that a person can allow (Allow reverted
/// files), and <paramref name="RevertedFileRestore"/> is how their newest request stands; both are empty outside
/// <c>review</c>. <paramref name="ChecksRun"/> is Foundry's own Checks Run behind the issue's checks verdict (ADR 0146),
/// and <see langword="null"/> for a repository whose provider runs the checks or an issue past no checks gate.
/// </summary>
public sealed record IssueDetail(
    Guid Id,
    int IssueNumber,
    string Title,
    string State,
    string RepositorySlug,
    DateTimeOffset DetectedAt,
    string Url,
    string Author,
    IReadOnlyList<string> Labels,
    IssueStateDetails? StateDetails,
    IssueKindDetails Kind,
    TriageVerdictDetails? Triage,
    IReadOnlyList<ClarificationDetails> Clarifications,
    string? RunKind,
    ImplementDemand? ImplementDemand,
    string? DemandReason,
    bool DemandEscalated,
    IssueSummary Summary,
    IReadOnlyList<RevertedFileOfferDetails> RevertedFileOffers,
    RevertedFileRestoreDetails? RevertedFileRestore,
    ChecksRunDetails? ChecksRun);

/// <summary>
/// A Checks Run Foundry ran for the issue (ADR 0146). <paramref name="State"/> is <c>queued</c>, <c>running</c> or
/// <c>finished</c>. <paramref name="StartedAt"/> is when the current or last attempt started, <see langword="null"/>
/// before the first. <paramref name="Result"/> (<c>passed</c>, <c>failed</c>, <c>could_not_run</c> or
/// <c>no_checks_script</c>), <paramref name="DurationSeconds"/> and <paramref name="LogTail"/> (already redacted) are
/// set only once the run finished; <paramref name="ExitCode"/> only for <c>failed</c>, and <see langword="null"/> there
/// when the run hit its 30-minute limit; <paramref name="Fault"/> only for <c>could_not_run</c>.
/// <paramref name="Wait"/> is set only while the run is queued.
/// </summary>
public sealed record ChecksRunDetails(
    string Commit,
    string State,
    DateTimeOffset? StartedAt,
    string? Result,
    int? ExitCode,
    string? Fault,
    int? DurationSeconds,
    string? LogTail,
    ChecksRunWaitDetails? Wait)
{
    public const string QueuedState = "queued";
    public const string RunningState = "running";
    public const string FinishedState = "finished";

    public const string PassedResult = "passed";
    public const string FailedResult = "failed";
    public const string CouldNotRunResult = "could_not_run";
    public const string NoChecksScriptResult = "no_checks_script";
}

/// <summary>
/// What a queued Checks Run waits for: <paramref name="Reason"/> is <c>docker</c>, <c>worker_image</c>,
/// <c>provider_host</c>, <c>checks_run</c> or <c>starting_shortly</c>. <paramref name="RepositorySlug"/> and
/// <paramref name="IssueNumber"/> name the run it waits for, set only for <c>checks_run</c>.
/// </summary>
public sealed record ChecksRunWaitDetails(string Reason, string? RepositorySlug, int? IssueNumber)
{
    public const string DockerReason = "docker";
    public const string WorkerImageReason = "worker_image";
    public const string ProviderHostReason = "provider_host";
    public const string ChecksRunReason = "checks_run";
    public const string StartingShortlyReason = "starting_shortly";
}

/// <summary>
/// A file the Diff gate reverted that a person can allow, as the newest run reverting it recorded it:
/// <paramref name="Reason"/> is <c>binary</c> or <c>oversized</c>, and <paramref name="FileUrl"/> links to the reverted
/// bytes on the provider, or is <see langword="null"/> when the run has no pull request to derive it from.
/// </summary>
public sealed record RevertedFileOfferDetails(string Path, string Reason, long SizeBytes, string Sha256, string? FileUrl);

/// <summary>How the issue's newest request to allow reverted files stands, keyed on <c>status</c>.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "status")]
[JsonDerivedType(typeof(Pending), typeDiscriminator: "pending")]
[JsonDerivedType(typeof(Refused), typeDiscriminator: "refused")]
[JsonDerivedType(typeof(Failed), typeDiscriminator: "failed")]
public abstract record RevertedFileRestoreDetails
{
    private RevertedFileRestoreDetails() { }

    /// <summary>A restore of <paramref name="Files"/> files waits for, or is in, the Publisher.</summary>
    public sealed record Pending(DateTimeOffset RequestedAt, int Files) : RevertedFileRestoreDetails;

    /// <summary>Foundry pushed nothing because a check failed; <paramref name="Reasons"/> names each.</summary>
    public sealed record Refused(IReadOnlyList<RevertedFileRestoreReasonDetails> Reasons) : RevertedFileRestoreDetails
    {
        public bool Equals(Refused? other) => other is not null && Reasons.SequenceEqual(other.Reasons);

        public override int GetHashCode() => Reasons.Aggregate(0, HashCode.Combine);
    }

    /// <summary>
    /// The restore could not finish. <paramref name="Reasons"/> is always empty: the failure's detail stays in the
    /// log, and the person can only try again.
    /// </summary>
    public sealed record Failed(IReadOnlyList<RevertedFileRestoreReasonDetails> Reasons) : RevertedFileRestoreDetails
    {
        public bool Equals(Failed? other) => other is not null && Reasons.SequenceEqual(other.Reasons);

        public override int GetHashCode() => Reasons.Aggregate(0, HashCode.Combine);
    }
}

/// <summary>
/// One refused check: <paramref name="Reason"/> is <c>blob_unreachable</c>, <c>path_changed</c> or <c>stale_head</c>,
/// and <paramref name="Path"/> is the file it names, <see langword="null"/> for a stale head.
/// </summary>
public sealed record RevertedFileRestoreReasonDetails(string Reason, string? Path)
{
    public const string BlobUnreachableReason = "blob_unreachable";
    public const string PathChangedReason = "path_changed";
    public const string StaleHeadReason = "stale_head";
}

/// <summary>
/// One round of the issue's clarification log (ADR 0096), oldest first in <see cref="IssueDetail.Clarifications"/>:
/// the questions a run asked and when and, once the round closed, the input that answered it and when it arrived.
/// <paramref name="Input"/> and <paramref name="AnsweredAt"/> are both <see langword="null"/> while the round is open.
/// <paramref name="Decisions"/> are the details triage settled itself in the round (ADR 0123); a round where triage
/// only decided has no questions, no input, and its decision time as <paramref name="AskedAt"/>. <paramref name="Feedback"/> is
/// set only on a round that recorded a person's pull request feedback (ADR 0126); such a round has no questions, no input,
/// no decisions, and the newest consumed comment's time as <paramref name="AskedAt"/>.
/// </summary>
public sealed record ClarificationDetails(
    IReadOnlyList<InputQuestion> Questions,
    IReadOnlyList<InputPartDetails>? Input,
    DateTimeOffset AskedAt,
    DateTimeOffset? AnsweredAt,
    IReadOnlyList<ClarificationDecisionDetails> Decisions,
    ClarificationFeedbackDetails? Feedback);

/// <summary>
/// A person's pull request feedback recorded on the clarification log: the consumed comments and how many beyond them
/// the consumption cutoff left out.
/// </summary>
public sealed record ClarificationFeedbackDetails(IReadOnlyList<ReviewCommentDetails> Comments, int OmittedCommentCount)
{
    public bool Equals(ClarificationFeedbackDetails? other) =>
        other is not null && OmittedCommentCount == other.OmittedCommentCount && Comments.SequenceEqual(other.Comments);

    public override int GetHashCode() => HashCode.Combine(Comments.Count, OmittedCommentCount);
}

/// <summary>
/// One review comment of a person's pull request feedback. <paramref name="Body"/> is untrusted, so it renders as text,
/// never as HTML. <paramref name="Path"/> and <paramref name="Line"/> locate an inline comment; a general comment has neither.
/// </summary>
public sealed record ReviewCommentDetails(string Body, string? Path, int? Line);

/// <summary>
/// A detail triage settled itself (ADR 0123). <paramref name="Ground"/> is <c>settled_business</c> or
/// <c>implementation_detail</c>. The question, decision and evidence are untrusted model output, so they render as
/// text, never as HTML.
/// </summary>
public sealed record ClarificationDecisionDetails(
    string Question,
    string Decision,
    string Ground,
    IReadOnlyList<string> Evidence)
{
    public const string SettledBusinessGround = "settled_business";
    public const string ImplementationDetailGround = "implementation_detail";

    public bool Equals(ClarificationDecisionDetails? other) =>
        other is not null
        && Question == other.Question
        && Decision == other.Decision
        && Ground == other.Ground
        && Evidence.SequenceEqual(other.Evidence);

    public override int GetHashCode() => HashCode.Combine(Question, Decision, Ground, Evidence.Count);
}

/// <summary>One part of a clarification round's input, as the dashboard renders it.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(Comments), typeDiscriminator: "comments")]
[JsonDerivedType(typeof(DescriptionEdited), typeDiscriminator: "descriptionEdited")]
[JsonDerivedType(typeof(BranchUpdated), typeDiscriminator: "branchUpdated")]
[JsonDerivedType(typeof(ContinuedWithoutAnswer), typeDiscriminator: "continuedWithoutAnswer")]
public abstract record InputPartDetails
{
    private InputPartDetails() { }

    /// <summary>The settled comments' text. It is untrusted, so it renders as text, never as HTML.</summary>
    public sealed record Comments(string Text) : InputPartDetails;

    /// <summary>The issue description was edited after the question was posted.</summary>
    public sealed record DescriptionEdited : InputPartDetails;

    /// <summary>
    /// Someone moved the branch from <paramref name="FromSha"/> (<see langword="null"/> when the branch did not exist
    /// when the question was posted) to <paramref name="ToSha"/>. <paramref name="CompareUrl"/> is the provider's
    /// compare view of the move, or the new head's commit page when there is no from SHA, and <see langword="null"/>
    /// when the issue URL has no known provider shape.
    /// </summary>
    public sealed record BranchUpdated(string? FromSha, string ToSha, string? CompareUrl) : InputPartDetails;

    /// <summary>No answer arrived, and an operator chose to continue anyway.</summary>
    public sealed record ContinuedWithoutAnswer : InputPartDetails;
}

/// <summary>
/// How the issue's kind was decided (ADR 0097): <paramref name="Source"/> is <c>labelled</c>, <c>triaged</c> or
/// <c>unclassified</c>, and <paramref name="Kind"/> is <see langword="null"/> only when unclassified.
/// <paramref name="ConflictingTriageKind"/> is set only when a label decided and triage judged a different kind;
/// nothing acts on it.
/// </summary>
public sealed record IssueKindDetails(string Source, string? Kind, string? ConflictingTriageKind)
{
    public const string LabelledSource = "labelled";
    public const string TriagedSource = "triaged";
    public const string UnclassifiedSource = "unclassified";
}

/// <summary>
/// The issue's latest triage verdict: <paramref name="Outcome"/> is <c>ready</c>, <c>needs_input</c> or <c>blocked</c>.
/// <paramref name="Screenshots"/> (<c>required</c> or <c>none</c>) and <paramref name="ScreenshotsReason"/> are
/// <see langword="null"/> unless the verdict is ready; a ready verdict that predates them reads <c>none</c> with no reason.
/// </summary>
public sealed record TriageVerdictDetails(
    string Outcome,
    string Kind,
    IReadOnlyList<string> Questions,
    DateTimeOffset DecidedAt,
    string? Screenshots = null,
    string? ScreenshotsReason = null)
{
    public const string RequiredScreenshots = "required";
    public const string NoScreenshots = "none";

    public const string ReadyOutcome = "ready";
    public const string NeedsInputOutcome = "needs_input";
    public const string BlockedOutcome = "blocked";
}

/// <summary>
/// The current state's fields. <paramref name="BranchUrl"/>, <paramref name="SideBranchName"/>,
/// <paramref name="SideBranchUrl"/> and <paramref name="DivergenceReason"/> are set only for <c>branch_diverged</c>: the
/// issue branch and the side branch the run's work was pushed to, with their web URLs on the provider, and why
/// (<c>branch-moved</c> or <c>force-push-protected</c>). <paramref name="ChecksPendingReason"/> is set only for
/// <c>checks_pending</c>: <c>after_run</c>, <c>head_moved</c>, <c>checks_rerun</c>, <c>catch_up</c> or <c>before_ready</c>.
/// <paramref name="MergeOutcome"/> and <paramref name="MergeSkippedReason"/> are set only for a <c>review</c> issue that
/// left merge-pending without a merge (ADR 0105). <paramref name="ReviewOutcome"/> and
/// <paramref name="ReviewSkippedReason"/> are set only for a <c>review</c> issue whose review run failed open (ADR 0113).
/// <paramref name="ReviewRunId"/> is the run of the issue's latest review verdict, in any state, once one was handled.
/// <paramref name="RebasePendingReason"/> is set only for
/// <c>rebase_pending</c>: <c>after_run</c>, <c>catch_up</c> or <c>before_ready</c>. <paramref name="CatchUpRound"/> and
/// <paramref name="CatchUpRoundLimit"/> are set while a catch-up (ADR 0111) has started: in <c>rebase_pending</c> or
/// <c>checks_pending</c> with reason <c>catch_up</c>, or in <c>merge_pending</c>. <paramref name="MergeWait"/> is set
/// only for a <c>merge_pending</c> issue waiting in the catch-up queue. <paramref name="BeforeReadyRounds"/> (the Before Ready
/// rebases the current code has spent) and <paramref name="BeforeReadyRoundLimit"/> are set only in <c>rebase_pending</c>
/// or <c>checks_pending</c> with reason <c>before_ready</c> (ADR 0128). <paramref name="ConflictWaitsFor"/> is set only for
/// a <c>review</c> issue whose pull request conflicts with the default branch while another issue's conflict fix holds
/// the repository's slot: it is that issue's number. <paramref name="VerifiedHeadSha"/> is set only for a <c>review</c>
/// issue: the head its checks verdict was read at, which a request to allow reverted files names.
/// </summary>
public sealed record IssueStateDetails(
    Guid? WorkerRunId,
    string? BranchName,
    DateTimeOffset? FeedbackCutoffAt,
    string? FailureReason,
    DateTimeOffset? FailedAt,
    DateTimeOffset? CompletedAt,
    IReadOnlyList<BlockerDetails>? BlockedBy,
    TransientRetryDetails? TransientRetry,
    string? ChecksOutcome = null,
    IReadOnlyList<FailingCheck>? FailingChecks = null,
    string? RevisionTriggerKind = null,
    int? ChecksFixAttempts = null,
    string? RebaseOutcome = null,
    string? RebaseSkippedReason = null,
    int? RebaseConflictAttempts = null,
    AwaitingInputDetails? AwaitingInput = null,
    string? BranchUrl = null,
    string? SideBranchName = null,
    string? SideBranchUrl = null,
    string? DivergenceReason = null,
    string? ChecksPendingReason = null,
    string? MergeOutcome = null,
    string? MergeSkippedReason = null,
    string? RebasePendingReason = null,
    int? CatchUpRound = null,
    int? CatchUpRoundLimit = null,
    MergeWaitDetails? MergeWait = null,
    string? ReviewOutcome = null,
    string? ReviewSkippedReason = null,
    Guid? ReviewRunId = null,
    int? BeforeReadyRounds = null,
    int? BeforeReadyRoundLimit = null,
    int? ConflictWaitsFor = null,
    string? VerifiedHeadSha = null);

/// <summary>
/// A merge-pending issue's place in its repository's catch-up queue (ADR 0111): <paramref name="Position"/> is 1-based,
/// 1 meaning next to catch up, and <paramref name="WaitingForIssueNumber"/> is the issue whose up-to-date pull request
/// merges first, when the queue head waits for one.
/// </summary>
public sealed record MergeWaitDetails(int Position, int? WaitingForIssueNumber);

/// <summary>
/// An awaiting-input issue's open questions and how their post stands (ADR 0096): <paramref name="PostStatus"/> is
/// <c>pending</c>, <c>posted</c> (with <paramref name="CommentUrl"/> when known) or <c>failed</c> (with
/// <paramref name="PostFailureReason"/> and, for a transient failure, <paramref name="NextPostAttemptAt"/>).
/// <paramref name="ResumeTarget"/> is where input sends the issue: <c>revision</c>, <c>continuation</c>, <c>fresh</c> or
/// <c>retriage</c>.
/// <paramref name="ReminderSentAt"/> is when the round's one reminder was posted, <see langword="null"/> until then.
/// <paramref name="ReminderDueAt"/> is when the reminder is due: the reminder delay after the post, or the retry time
/// after a failed reminder post. It is <see langword="null"/> while the question is unposted, once the reminder is sent,
/// and after its post failed permanently.
/// </summary>
public sealed record AwaitingInputDetails(
    IReadOnlyList<InputQuestion> Questions,
    string PostStatus,
    DateTimeOffset? PostedAt,
    string? CommentUrl,
    string? PostFailureReason,
    DateTimeOffset? NextPostAttemptAt,
    string ResumeTarget,
    DateTimeOffset? ReminderSentAt,
    DateTimeOffset? ReminderDueAt);

/// <summary>
/// An open issue blocking this one. <paramref name="Reason"/> is the triage verdict's reason for a blocker it named,
/// and <see langword="null"/> for a blocker a person linked or when the latest verdict names none.
/// </summary>
public sealed record BlockerDetails(int IssueNumber, string? Reason);

public sealed record TransientRetryDetails(
    int AttemptNumber,
    int MaxAttempts,
    bool IsExhausted,
    DateTimeOffset? NextAttemptDueAt);
