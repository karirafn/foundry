using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;

namespace Foundry.Modules.Issues.Domain.Entities;

public abstract class Issue : AggregateRoot<IssueId>, IStateMachine<Issue>
{
    // Private parameterless constructor for EF Core materialization.
    private protected Issue() : base(IssueId.New())
    {
    }

    /// <param name="id">The issue's id, kept across every state.</param>
    /// <param name="enteredStateAt">
    /// When the issue entered this state. Required so that no transition can leave it unstamped: the generic
    /// transition has no clock, so each state's factory receives the time from its caller.
    /// </param>
    protected Issue(IssueId id, DateTimeOffset enteredStateAt) : base(id)
    {
        if (enteredStateAt == DateTimeOffset.MinValue)
        {
            throw new ArgumentOutOfRangeException(
                nameof(enteredStateAt),
                "An issue state needs the time it was entered; the default value is not a time.");
        }

        EnteredStateAt = enteredStateAt;
    }

    // The persisted label half of KindClassification: the labelled kind, or null when no label decided it. The
    // triage half is the latest TriageVerdict's kind.
    private IssueKind? _labelledKind;

    /// <summary>
    /// How the issue's kind was decided: a kind label beats the latest triage verdict's kind, and neither is
    /// unclassified (ADR 0097). A label change re-derives the label half only, so removing the last kind label from a
    /// triaged issue leaves it triaged.
    /// </summary>
    public KindClassification KindClassification => KindClassification.From(_labelledKind, TriageVerdict?.Kind);

    /// <summary>
    /// The latest verdict a triage run returned (ADR 0097), or <see langword="null"/> when the issue was never triaged.
    /// Carried through every transition with the shared properties.
    /// </summary>
    public TriageVerdict? TriageVerdict { get; private set; }

    /// <summary>
    /// The kind triage judged when a label decided a different one, or <see langword="null"/>. Recorded only: the label
    /// decides, and nothing acts on the difference.
    /// </summary>
    public IssueKind? ConflictingTriageKind =>
        _labelledKind is not null && TriageVerdict is { } verdict && verdict.Kind != _labelledKind
            ? verdict.Kind
            : null;

    /// <summary>
    /// The fingerprint of the spec the issue body stated when the latest triage run was dispatched, recorded when that
    /// run completed; <see langword="null"/> for an issue no triage run has recorded one for. Carried through every
    /// transition with the shared properties.
    /// </summary>
    public SpecHash? TriagedSpecHash { get; private set; }

    // The two persisted halves of OpenWork: the branch is set whenever there is open work, the pull request only when
    // the work has one.
    private string? _openWorkBranchName;
    private string? _openWorkPullRequestUrl;

    /// <summary>
    /// The branch, and the pull request when there is one, the issue already has while it is back in triage, or
    /// <see langword="null"/> when it has none. Carried through every transition with the shared properties; a ready
    /// verdict resumes it on that branch (a <see cref="RevisionTrigger.SpecChanged"/> revision with a pull request, a
    /// continuation without one) and consumes it.
    /// </summary>
    public OpenWork? OpenWork =>
        _openWorkBranchName is not { } branchName ? null
        : _openWorkPullRequestUrl is { } pullRequestUrl ? OpenWork.Of(branchName, pullRequestUrl)
        : OpenWork.OnBranch(branchName);

    public MonitoredRepositoryId MonitoredRepositoryId { get; private set; }

    public int IssueNumber { get; private set; }

    public string Title { get; private set; } = string.Empty;

    public IssueAuthor Author { get; private set; } = null!;

    public ProviderUrl Url { get; private set; } = null!;

    public IReadOnlyList<string> Labels { get; private set; } = [];

    public DateTimeOffset DetectedAt { get; private set; }

    /// <summary>
    /// When the issue's first worker run of any kind was claimed, or <see langword="null"/> before its first claim.
    /// Carried through every transition with the shared properties, so a later claim, retry or failure keeps it.
    /// </summary>
    public DateTimeOffset? StartedAt { get; private set; }

    /// <summary>
    /// When the issue entered its current state: the transition that created this state instance, or
    /// <see cref="DetectedAt"/> for the detected state. Never carried over from the state being left.
    /// </summary>
    public DateTimeOffset EnteredStateAt { get; private set; }

    public IReadOnlyList<int> BlockedBy { get; private set; } = [];

    /// <summary>
    /// The issue's append-only clarification log (ADR 0096): every round a run asked a person, triage decided, or a
    /// person's pull request feedback requested, oldest first. Carried through every transition with the shared
    /// properties, so an answer lasts as long as the issue does.
    /// </summary>
    public IReadOnlyList<Clarification> Clarifications { get; private set; } = [];

    /// <summary>
    /// True once a person's review feedback has driven a revision (issue #917): Foundry then never merges the pull
    /// request on its own, and the issue waits in review for the person. Set only by a review-feedback revision and
    /// carried through every transition with the shared properties, so no detour (a failed run, a question, a retry)
    /// drops it.
    /// </summary>
    public bool HasPersonFeedback { get; private set; }

    /// <summary>
    /// How many times the issue's Implement step has run against published work, starting at 1. A revision trigger
    /// (review findings, a person's feedback, failed checks, a rebase conflict, a rewritten spec) starts a new round;
    /// a retry, a resume after answers and a continuation stay in the same round. Carried through every transition
    /// with the shared properties.
    /// </summary>
    public int Round { get; private set; } = 1;

    /// <summary>
    /// The URL of the pull request Foundry marked ready for review, or <see langword="null"/> when it marked none.
    /// Carried through every transition with the shared properties; only <see cref="IsPullRequestMarkedReady"/> tells
    /// whether it is the issue's current pull request.
    /// </summary>
    public string? MarkedReadyPullRequestUrl { get; private set; }

    /// <summary>
    /// True when Foundry marked the issue's current pull request ready for review. Keyed to the URL, so a new pull
    /// request (a fresh run after a retry) is unmarked without any reset, and a person's later re-draft stands.
    /// </summary>
    public bool IsPullRequestMarkedReady =>
        LinkedPullRequestUrl is { } linked && linked == MarkedReadyPullRequestUrl;

    /// <summary>
    /// The most review-driven revisions (<see cref="RevisionTrigger.ReviewFindings"/>) a round of review may start
    /// before a changes-requested verdict goes to a person instead (ADR 0113). Bounds a reviewer/implementer loop.
    /// </summary>
    public const int ReviewMaxFixRuns = 2;

    /// <summary>
    /// How many review-driven revisions the current round has started. Carried through every transition with the
    /// shared properties, so no detour (a failed run, a question, a rebase) resets it; only a person-triggered round
    /// (a person's review feedback, or a push while in review) starts it again at zero.
    /// </summary>
    public int ReviewFixAttempts { get; private set; }

    /// <summary>
    /// The files the Diff gate reverted in the issue's runs since the last person-started round. No run can restore a
    /// reverted file, so while any is recorded a review that requests changes goes to a person instead of a fix run
    /// (ADR 0113). Carried through every transition with the shared properties; cleared with
    /// <see cref="ReviewFixAttempts"/> when a person starts a new round.
    /// </summary>
    public IReadOnlyList<string> GateRevertedPaths { get; private set; } = [];

    /// <summary>
    /// How many checks fix runs (<see cref="RevisionTrigger.FailedChecks"/>) the current pushed code has spent, capped
    /// by <see cref="ChecksPendingIssue.ChecksMaxFixPushes"/>. Carried through every transition with the shared
    /// properties, so no detour drops it; only new code (a fresh run, a person's push or feedback, a findings fix)
    /// starts it again at zero. An after-run rebase onto new default-branch commits may also start it over once
    /// (<see cref="BaseMovedFixBudgetGranted"/>).
    /// </summary>
    public int ChecksFixAttempts { get; private set; }

    /// <summary>
    /// True once an after-run rebase onto new default-branch commits gave the exhausted checks fix budget its one fresh
    /// start: the next red verdict is about code the base changed. Carried with the shared properties; only a reset of
    /// <see cref="ChecksFixAttempts"/> by new work or a person re-arms it, so a busy default branch cannot loop fix runs.
    /// </summary>
    public bool BaseMovedFixBudgetGranted { get; private set; }

    /// <summary>
    /// The most Before Ready rebases (<see cref="RebasePendingReason.BeforeReady"/>) the current code may spend before
    /// the next one only reads whether the branch fell behind (ADR 0128). Bounds a rebase, checks and review loop.
    /// </summary>
    public const int MaxBeforeReadyRounds = 3;

    /// <summary>
    /// How many Before Ready rebases the current code has spent: every one that did not find the branch up to date.
    /// Carried through every transition with the shared properties, so no state drops it; only new code (an implement
    /// run that opened a pull request, a revision driven by review findings, failed checks, a person or a rewritten
    /// spec, or a person's push) starts it again at zero.
    /// </summary>
    public int BeforeReadyRounds { get; private set; }

    /// <summary>
    /// True once a revision for review findings or failed checks was queued (Demand Escalation): the issue's implement
    /// runs are then <see cref="ImplementDemand.Demanding"/> whatever triage judged. Set only by
    /// <see cref="EscalateDemand"/> and carried through every transition with the shared properties; nothing resets it,
    /// because a re-triage or a person's input is no evidence the earlier code was easy.
    /// </summary>
    public bool DemandEscalated { get; private set; }

    /// <summary>
    /// When the demand first escalated, or <see langword="null"/> when it never did or escalated before the time was
    /// recorded. A later escalation keeps the first.
    /// </summary>
    public DateTimeOffset? DemandEscalatedAt { get; private set; }

    /// <summary>
    /// The <see cref="RevisionTrigger.Discriminator"/> of the revision that first escalated the demand, or
    /// <see langword="null"/> when it never did or escalated before the cause was recorded. A later escalation keeps
    /// the first.
    /// </summary>
    public string? DemandEscalationCause { get; private set; }

    /// <summary>
    /// The Implement Demand the issue's implement runs use: demanding once escalated, otherwise the latest ready
    /// verdict's demand. No verdict, or a needs-input or blocked one, is demanding: a missing judgment takes the
    /// demanding model.
    /// </summary>
    public ImplementDemand ImplementDemand =>
        !DemandEscalated && TriageVerdict is TriageVerdict.Ready ready ? ready.Demand : ImplementDemand.Demanding;

    /// <summary>
    /// Whether the issue's implement runs owe pull request screenshots: the latest ready verdict's judgment. No verdict, or a
    /// needs-input or blocked one, owes none. Demand Escalation does not change it.
    /// </summary>
    public ScreenshotRequirement Screenshots =>
        TriageVerdict is TriageVerdict.Ready ready ? ready.Screenshots : ScreenshotRequirement.None;

    /// <summary>
    /// What the issue's implement runs' pull request descriptions must record: the latest ready verdict's items. No
    /// verdict, or a needs-input or blocked one, lists none.
    /// </summary>
    public IReadOnlyList<string> DescriptionItems =>
        TriageVerdict is TriageVerdict.Ready ready ? ready.DescriptionItems : [];

    /// <summary>
    /// The issue's most recent review verdict (ADR 0113), or <see langword="null"/> when no review completed. Carried
    /// through every transition with the shared properties, so a later review of an unchanged change can carry it.
    /// </summary>
    public LatestReview? LatestReview { get; private set; }

    /// <summary>The round still waiting for input, or <see langword="null"/> when every round is answered.</summary>
    public Clarification.Asked? OpenClarification =>
        Clarifications.Count > 0 && Clarifications[^1] is Clarification.Asked { IsOpen: true } open ? open : null;

    /// <summary>
    /// The URL of the pull request this issue carries, or <c>null</c> when the current state has none.
    /// Every state that stores a PR URL overrides this beside its stored field, normalizing an empty
    /// stored value (e.g. a continuable failure or completion without a PR) to <c>null</c>.
    /// </summary>
    public virtual string? LinkedPullRequestUrl => null;

    /// <summary>The part of the lifecycle that currently owns the issue.</summary>
    public abstract IssueStage Stage { get; }

    // Must be the same for every instance of a state type and must not read instance fields:
    // IssueStateRegistry.Resting asks one field-less instance per type, and that set is the SQL behind the
    // irreversible hard delete of an untracked issue.
    internal abstract IssueClosedReaction IssueClosedReaction { get; }

    // Unlike IssueClosedReaction, this may read instance fields: no SQL query is derived from it, so a state may
    // answer per instance (AwaitingInput fails only while its resume target holds a pull request).
    internal abstract PullRequestClosedReaction PullRequestClosedReaction { get; }

    /// <summary>True when the issue progresses only after a person acts.</summary>
    public abstract bool NeedsAction { get; }

    /// <summary>
    /// True when the issue is waiting for a worker run to be dispatched: queued, or detected or blocked before it can
    /// be queued.
    /// </summary>
    public abstract bool AwaitsDispatch { get; }

    /// <summary>
    /// True when the issue waits for its open blockers to close before it can move on: blocked, or blocked before
    /// triage.
    /// </summary>
    public abstract bool WaitsOnBlockers { get; }

    /// <summary>
    /// Why the issue entered this state, as a wire token: a failure's category, a revision's or publish's trigger, a
    /// pending or diverged state's reason, or the checks, merge or review outcome that led here. <see langword="null"/>
    /// for plain progress. Recorded on the issue's step transition log.
    /// </summary>
    public abstract string? TransitionCause { get; }

    /// <summary>The time bucket this state's time counts toward when time is attributed by state.</summary>
    public abstract TimeBucket TimeBucket { get; }

    /// <summary>
    /// Who caused the issue to enter this state, and the worker run that did, recorded on the step transition log.
    /// Not persisted on the issue: a state carries it only from its transition to the save that adds it.
    /// </summary>
    public TransitionOrigin TransitionOrigin { get; private set; } = TransitionOrigin.System;

    /// <summary>
    /// The issue's current step on its lifecycle path. A working issue whose run publishes sits on
    /// <see cref="IssueLifecycleStep.Publish"/> instead, read from the run by <see cref="IssueLifecyclePath"/>.
    /// </summary>
    public abstract IssueLifecycleStep LifecycleStep { get; }

    /// <summary>
    /// The kind of worker run the issue will run when it is next dispatched, or <see langword="null"/> when the state
    /// has no run ahead (in-flight states also return <see langword="null"/> for now).
    /// </summary>
    public abstract RunKind? RunKind { get; }

    private protected static string? NullIfEmpty(string value) =>
        string.IsNullOrEmpty(value) ? null : value;

    /// <summary>True for states that are hard-deleted when the provider untracks the issue.</summary>
    public bool IsRestingState() => IssueClosedReaction is IssueClosedReaction.Rest;

    /// <summary>
    /// Reacts to the provider issue closing: the completed issue when this state completes, otherwise
    /// <see langword="null"/>.
    /// </summary>
    public CompletedIssue? ReactToProviderIssueClosed(bool pullRequestMerged, DateTimeOffset closedAt) =>
        IssueClosedReaction is IssueClosedReaction.Complete complete
            ? complete.ToCompleted(closedAt).WithPullRequestMerged(pullRequestMerged)
            : null;

    private const string PullRequestClosedFailureReason = "Pull request closed without merge";

    /// <summary>
    /// Reacts to the pull request closing without merging: the continuably failed issue when this state fails,
    /// otherwise <see langword="null"/>.
    /// </summary>
    public ContinuableFailedIssue? ReactToProviderPullRequestClosed(DateTimeOffset closedAt) =>
        PullRequestClosedReaction is PullRequestClosedReaction.Fail fail
            ? fail.ToFailed(PullRequestClosedFailureReason, FailureCategory.PrClosed, closedAt)
            : null;

    internal void RecordTransitionOrigin(TransitionOrigin origin)
    {
        ArgumentNullException.ThrowIfNull(origin);

        TransitionOrigin = origin;
    }

    internal void SetBlockedBy(IReadOnlyList<int> blockers)
    {
        BlockedBy = blockers.Count <= TriageVerdict.Blocked.MaxBlockers
            ? blockers
            : blockers.Take(TriageVerdict.Blocked.MaxBlockers).ToList();
    }

    public void UpdateDetails(string title, IReadOnlyList<string> labels, KindClassification kindClassification)
    {
        Title = title;
        Labels = labels;
        _labelledKind = LabelledKindOf(kindClassification);
    }

    protected void SetSharedProperties(
        MonitoredRepositoryId monitoredRepositoryId,
        int issueNumber,
        string title,
        IssueAuthor author,
        ProviderUrl url,
        IReadOnlyList<string> labels,
        DateTimeOffset detectedAt,
        KindClassification kindClassification)
    {
        MonitoredRepositoryId = monitoredRepositoryId;
        IssueNumber = issueNumber;
        Title = title;
        Author = author;
        Url = url;
        Labels = labels;
        DetectedAt = detectedAt;
        _labelledKind = LabelledKindOf(kindClassification);
    }

    /// <summary>Carries every shared property, the clarification log included, from the state being left.</summary>
    private protected void CopySharedPropertiesFrom(Issue source)
    {
        SetSharedProperties(
            source.MonitoredRepositoryId,
            source.IssueNumber,
            source.Title,
            source.Author,
            source.Url,
            source.Labels,
            source.DetectedAt,
            KindClassification.Unclassified);
        _labelledKind = source._labelledKind;
        TriageVerdict = source.TriageVerdict;
        Clarifications = source.Clarifications;
        HasPersonFeedback = source.HasPersonFeedback;
        Round = source.Round;
        MarkedReadyPullRequestUrl = source.MarkedReadyPullRequestUrl;
        ReviewFixAttempts = source.ReviewFixAttempts;
        GateRevertedPaths = source.GateRevertedPaths;
        ChecksFixAttempts = source.ChecksFixAttempts;
        BaseMovedFixBudgetGranted = source.BaseMovedFixBudgetGranted;
        BeforeReadyRounds = source.BeforeReadyRounds;
        StartedAt = source.StartedAt;
        DemandEscalated = source.DemandEscalated;
        DemandEscalatedAt = source.DemandEscalatedAt;
        DemandEscalationCause = source.DemandEscalationCause;
        LatestReview = source.LatestReview;
        TriagedSpecHash = source.TriagedSpecHash;
        _openWorkBranchName = source._openWorkBranchName;
        _openWorkPullRequestUrl = source._openWorkPullRequestUrl;
    }

    /// <summary>
    /// Records that Foundry marked <paramref name="pullRequestUrl"/> ready for review. Only the issue's current pull
    /// request is recorded, so a late event for an earlier pull request cannot unmark the current one. Returns
    /// <see langword="false"/> when nothing changed: the issue holds no such pull request, or it is already recorded.
    /// </summary>
    public bool RecordPullRequestMarkedReady(string pullRequestUrl)
    {
        if (LinkedPullRequestUrl is not { } linked || linked != pullRequestUrl || IsPullRequestMarkedReady)
        {
            return false;
        }

        MarkedReadyPullRequestUrl = linked;
        return true;
    }

    /// <summary>A worker run is claimed: the first claim of any run kind starts the issue, later ones keep it.</summary>
    private protected void RecordStarted(DateTimeOffset claimedAt)
    {
        StartedAt ??= claimedAt;
    }

    /// <summary>A revision trigger sends the issue back to implement: a new round starts.</summary>
    private protected void StartRound()
    {
        Round++;
    }

    /// <summary>A checks fix run is queued: it spends one of the pushed code's checks fix runs.</summary>
    private protected void RecordChecksFix()
    {
        ChecksFixAttempts++;
    }

    /// <summary>
    /// New code or a person reached the branch: the checks get their full fix budget again, and a later base move may
    /// grant its fresh start again.
    /// </summary>
    private protected void ResetChecksFixAttempts()
    {
        ChecksFixAttempts = 0;
        BaseMovedFixBudgetGranted = false;
    }

    /// <summary>
    /// An after-run rebase moved the branch onto new default-branch commits while the budget was spent: the checks get
    /// their full fix budget once more, and the grant stays spent until <see cref="ResetChecksFixAttempts"/> re-arms it.
    /// </summary>
    private protected void GrantBaseMovedFixBudget()
    {
        ChecksFixAttempts = 0;
        BaseMovedFixBudgetGranted = true;
    }

    /// <summary>
    /// No new code follows: a red verdict goes to a person instead of spending a fix run on code nobody changed
    /// (ADR 0108), unless a later after-run rebase moves the base (<see cref="GrantBaseMovedFixBudget"/>).
    /// </summary>
    private protected void ExhaustChecksFixAttempts()
    {
        ChecksFixAttempts = ChecksPendingIssue.ChecksMaxFixPushes;
    }

    /// <summary>A Before Ready rebase did not find the branch up to date: it spends one of the code's rounds.</summary>
    private protected void RecordBeforeReadyRound()
    {
        BeforeReadyRounds++;
    }

    /// <summary>New code reached the branch: the Before Ready rebase gets its full rounds again.</summary>
    private protected void ResetBeforeReadyRounds()
    {
        BeforeReadyRounds = 0;
    }

    /// <summary>Records the verdict a review run completed with; the next state carries it.</summary>
    private protected void RecordLatestReview(LatestReview latestReview)
    {
        ArgumentNullException.ThrowIfNull(latestReview);
        LatestReview = latestReview;
    }

    /// <summary>The reviewer's findings drive this revision: it spends one of the round's review fix runs.</summary>
    private protected void RecordReviewFix()
    {
        ReviewFixAttempts++;
    }

    /// <summary>
    /// Review or checks found defects in the issue's code: its implement runs are demanding from here on, so a routine
    /// judgment that proved wrong exits to the demanding model on its own.
    /// </summary>
    private protected void EscalateDemand(RevisionTrigger cause, DateTimeOffset escalatedAt)
    {
        if (DemandEscalated)
        {
            return;
        }

        DemandEscalated = true;
        DemandEscalatedAt = escalatedAt;
        DemandEscalationCause = cause.Discriminator;
    }

    /// <summary>The Diff gate reverted <paramref name="paths"/> in a run of the issue; each path is kept once.</summary>
    internal void RecordGateRevertedPaths(IReadOnlyList<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (paths.Count == 0)
        {
            return;
        }

        GateRevertedPaths = [.. GateRevertedPaths.Union(paths, StringComparer.Ordinal)];
    }

    /// <summary>
    /// A person started a new round of review: the reviewer gets its full fix budget again, and files the Diff gate
    /// reverted before it no longer hold a findings fix back, since the person's round may have restored them.
    /// </summary>
    private protected void ResetReviewFixAttempts()
    {
        ReviewFixAttempts = 0;
        GateRevertedPaths = [];
    }

    /// <summary>
    /// A person's review feedback drives this revision: Foundry no longer merges on its own, the person's round gives
    /// the reviewer its full fix budget again, and the consumed batch joins the clarification log as a requested round
    /// (ADR 0126), received when its newest comment arrived or, with no comment time, at the transition.
    /// </summary>
    private protected void RecordPersonFeedback(
        IReadOnlyList<ReviewComment> comments,
        int omittedCommentCount,
        DateTimeOffset? newestCommentAt,
        DateTimeOffset transitionedAt)
    {
        Clarification.Requested requested = Clarification.Request(comments, omittedCommentCount, newestCommentAt ?? transitionedAt);

        HasPersonFeedback = true;
        ResetReviewFixAttempts();
        Clarifications = [.. Clarifications, requested];
    }

    // Only a label decides the label half: a classification derived from labels is Labelled or Unclassified.
    private static IssueKind? LabelledKindOf(KindClassification kindClassification) =>
        kindClassification is KindClassification.Labelled labelled ? labelled.Kind : null;

    /// <summary>Records the fingerprint of the spec the completed triage run judged; the next state carries it.</summary>
    private protected void RecordTriagedSpecHash(SpecHash triagedSpecHash)
    {
        ArgumentNullException.ThrowIfNull(triagedSpecHash);
        TriagedSpecHash = triagedSpecHash;
    }

    /// <summary>The issue goes back to triage holding <paramref name="openWork"/>; the next state carries it.</summary>
    private protected void HoldOpenWork(OpenWork openWork)
    {
        ArgumentNullException.ThrowIfNull(openWork);
        _openWorkBranchName = openWork.BranchName;
        _openWorkPullRequestUrl = openWork.PullRequestUrl;
    }

    /// <summary>The revision resumed the open work: its state carries the branch and pull request from here on.</summary>
    private protected void ReleaseOpenWork()
    {
        _openWorkBranchName = null;
        _openWorkPullRequestUrl = null;
    }

    /// <summary>Records the latest triage verdict; its kind decides the issue's kind only while no label does.</summary>
    private protected void RecordTriageVerdict(TriageVerdict verdict)
    {
        ArgumentNullException.ThrowIfNull(verdict);

        TriageVerdict = verdict;
    }

    /// <summary>
    /// Leaves triage through the dependency check (ADR 0097): queued when the issue has no open blockers, blocked
    /// otherwise, so an issue with open blockers is never queued. An issue holding <see cref="OpenWork"/> resumes it on
    /// its branch instead of a fresh run (a <see cref="RevisionTrigger.SpecChanged"/> revision with a pull request, a
    /// continuation without one), so the branch name is never recomputed and no second branch or pull request opens. A ready <paramref name="verdict"/> is recorded on the next
    /// state; skipping triage records none.
    /// </summary>
    private protected Issue ReleaseThroughDependencyCheck(TriageVerdict.Ready? verdict, DateTimeOffset transitionedAt)
    {
        if (OpenWork is { } openWork)
        {
            return ResumeOpenWork(verdict, openWork, transitionedAt);
        }

        if (BlockedBy.Count == 0)
        {
            FreshQueuedIssue queued = FreshQueuedIssue.FromTriage(this, verdict, transitionedAt);
            AddDomainEvent(new Events.IssueQueued(Id, MonitoredRepositoryId));
            return queued;
        }

        BlockedIssue blocked = BlockedIssue.FromTriage(this, verdict, transitionedAt);
        AddDomainEvent(new Events.IssueBlocked(Id, MonitoredRepositoryId));
        return blocked;
    }

    private Issue ResumeOpenWork(TriageVerdict.Ready? verdict, OpenWork openWork, DateTimeOffset transitionedAt)
    {
        if (openWork.PullRequestUrl is not { } pullRequestUrl)
        {
            return ResumeContinuation(verdict, openWork.BranchName, transitionedAt);
        }

        if (BlockedBy.Count == 0)
        {
            RevisionQueuedIssue queued = RevisionQueuedIssue.FromTriage(
                this,
                verdict,
                openWork.BranchName,
                pullRequestUrl,
                transitionedAt);
            AddDomainEvent(new Events.IssueRevisionQueued(Id, MonitoredRepositoryId));
            return queued;
        }

        RevisionBlockedIssue blocked = RevisionBlockedIssue.FromTriage(
            this,
            verdict,
            openWork.BranchName,
            pullRequestUrl,
            transitionedAt);
        AddDomainEvent(new Events.IssueRevisionBlocked(Id, MonitoredRepositoryId));
        return blocked;
    }

    private Issue ResumeContinuation(TriageVerdict.Ready? verdict, string branchName, DateTimeOffset transitionedAt)
    {
        if (BlockedBy.Count == 0)
        {
            ContinuationQueuedIssue queued = ContinuationQueuedIssue.FromTriage(this, verdict, branchName, transitionedAt);
            AddDomainEvent(new Events.IssueContinuationQueued(Id, MonitoredRepositoryId));
            return queued;
        }

        ContinuationBlockedIssue blocked = ContinuationBlockedIssue.FromTriage(this, verdict, branchName, transitionedAt);
        AddDomainEvent(new Events.IssueContinuationBlocked(Id, MonitoredRepositoryId));
        return blocked;
    }

    private protected void AskClarification(
        IReadOnlyList<InputQuestion> questions,
        IReadOnlyList<TriageDecision> decisions,
        DateTimeOffset askedAt,
        WorkerRunId askedByRunId)
    {
        // A round left open when its issue moved on without input (closed, or its pull request closed) stays open in
        // the log; the new round is appended after it.
        Clarifications = [.. Clarifications, Clarification.Ask(questions, decisions, askedAt, askedByRunId)];
    }

    /// <summary>Records the details triage settled itself without asking (ADR 0123); none records nothing.</summary>
    private protected void RecordDecisions(IReadOnlyList<TriageDecision> decisions, DateTimeOffset decidedAt)
    {
        ArgumentNullException.ThrowIfNull(decisions);

        if (decisions.Count == 0)
        {
            return;
        }

        Clarifications = [.. Clarifications, Clarification.Decide(decisions, decidedAt)];
    }

    private protected void AnswerClarification(ClarificationInput input, DateTimeOffset answeredAt)
    {
        Clarification.Asked open = OpenClarification
            ?? throw new InvalidOperationException("No clarification round is open.");

        Clarifications = [.. Clarifications.Take(Clarifications.Count - 1), open.Answer(input, answeredAt)];
    }
}
