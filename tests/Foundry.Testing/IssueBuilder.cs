using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;
using Foundry.Testing;

namespace Foundry.Testing;

/// <summary>
/// Builds Issue lifecycle states via the real production transition path
/// (DetectedIssue.Detect → QueueTriage → … → Claim → …). Intent-named terminals
/// replay the domain transitions rather than stamping properties directly.
///
/// Domain-events note: each production transition raises its domain event on the
/// <em>source</em> aggregate (the object the method is called on), not on the
/// returned aggregate. Every terminal therefore yields a fresh aggregate with an
/// empty domain-events list, so tests can call one more transition and assert
/// ShouldHaveSingleItem() without noise from the construction chain.
/// </summary>
public sealed class IssueBuilder
{
    private MonitoredRepositoryId _monitoredRepositoryId = MonitoredRepositoryId.New();
    private int _issueNumber = 1;
    private string _title = "Test Issue";
    private IssueAuthor _author = IssueAuthor.Create("octocat").ValueOrThrow();
    private ProviderUrl _url = ProviderUrl.Create("https://github.com/owner/repo/issues/1").ValueOrThrow();
    private IReadOnlyList<string> _labels = ["foundry"];
    private DateTimeOffset _detectedAt = DateTimeOffset.UtcNow;
    private KindClassification _kindClassification = KindClassification.Unclassified;
    private IReadOnlyList<int> _blockedBy = [];
    private IReadOnlyList<string> _gateRevertedPaths = [];

    private WorkerRunId _workerRunId = WorkerRunId.New();
    private string _branchName = "feat/1-test";
    private string _pullRequestUrl = "https://github.com/owner/repo/pull/1";
    private DateTimeOffset _feedbackCutoffAt = DateTimeOffset.UtcNow;
    private DateTimeOffset _enteredChecksPendingAt = DateTimeOffset.UtcNow;
    private ChecksOutcome _checksOutcome = new ChecksOutcome.Passed();
    private RebaseOutcome _rebaseOutcome = new RebaseOutcome.UpToDate();
    private string? _verifiedHeadSha = "4f2c9e1a7b3d5f6e8a0c2b4d6f8e0a1c3b5d7f9e";
    private DateTimeOffset _completedAt = DateTimeOffset.UtcNow;
    private DateTimeOffset _failedAt = DateTimeOffset.UtcNow;
    private string _failureReason = "Container exited with code 1";
    private FailureCategory _failureCategory = FailureCategory.NonZeroExit;
    private IReadOnlyList<ReviewComment> _reviewComments = [new ReviewComment("Please fix.")];
    private int _omittedCommentCount;
    private DateTimeOffset? _newestCommentAt;
    private DateTimeOffset _runStartedAt = DateTimeOffset.UtcNow;
    private DateTimeOffset _transitionedAt = DateTimeOffset.UtcNow;
    private bool _autoMerge;
    private IReadOnlyList<FailingCheck> _failingChecks =
    [
        new FailingCheck("ci/build", "failure", "https://github.com/owner/repo/actions/runs/1"),
    ];

    /// <summary>
    /// Exposes the configured worker run id so assertions can anchor to the aggregate's id. (AC #3)
    /// </summary>
    public WorkerRunId WorkerRunId => _workerRunId;

    public IssueBuilder WithMonitoredRepositoryId(MonitoredRepositoryId value) { _monitoredRepositoryId = value; return this; }

    public IssueBuilder WithIssueNumber(int value) { _issueNumber = value; return this; }

    public IssueBuilder WithTitle(string value) { _title = value; return this; }

    public IssueBuilder WithAuthor(IssueAuthor value) { _author = value; return this; }

    public IssueBuilder WithUrl(ProviderUrl value) { _url = value; return this; }

    public IssueBuilder WithLabels(IEnumerable<string> value) { _labels = [.. value]; return this; }

    public IssueBuilder WithDetectedAt(DateTimeOffset value) { _detectedAt = value; return this; }

    public IssueBuilder WithKindClassification(KindClassification value) { _kindClassification = value; return this; }

    public IssueBuilder WithWorkerRunId(WorkerRunId value) { _workerRunId = value; return this; }

    public IssueBuilder WithBranchName(string value) { _branchName = value; return this; }

    public IssueBuilder WithPullRequestUrl(string value) { _pullRequestUrl = value; return this; }

    public IssueBuilder WithFeedbackCutoffAt(DateTimeOffset value) { _feedbackCutoffAt = value; return this; }

    public IssueBuilder WithEnteredChecksPendingAt(DateTimeOffset value) { _enteredChecksPendingAt = value; return this; }

    public IssueBuilder WithChecksOutcome(ChecksOutcome value) { _checksOutcome = value; return this; }

    public IssueBuilder WithRebaseOutcome(RebaseOutcome value) { _rebaseOutcome = value; return this; }

    /// <summary>The head commit the checks verdict that moved the issue into review was read against.</summary>
    public IssueBuilder WithVerifiedHeadSha(string? value) { _verifiedHeadSha = value; return this; }

    public IssueBuilder WithCompletedAt(DateTimeOffset value) { _completedAt = value; return this; }

    public IssueBuilder WithFailedAt(DateTimeOffset value) { _failedAt = value; return this; }

    public IssueBuilder WithFailureReason(string value) { _failureReason = value; return this; }

    public IssueBuilder WithFailureCategory(FailureCategory value) { _failureCategory = value; return this; }

    public IssueBuilder WithReviewComments(IEnumerable<ReviewComment> value) { _reviewComments = [.. value]; return this; }

    public IssueBuilder WithOmittedCommentCount(int value) { _omittedCommentCount = value; return this; }

    public IssueBuilder WithNewestCommentAt(DateTimeOffset value) { _newestCommentAt = value; return this; }

    public IssueBuilder WithRunStartedAt(DateTimeOffset value) { _runStartedAt = value; return this; }

    /// <summary>The time every transition the builder replays happens at, so each built state entered it then.</summary>
    public IssueBuilder WithAutoMerge(bool value) { _autoMerge = value; return this; }

    public IssueBuilder WithTransitionedAt(DateTimeOffset value) { _transitionedAt = value; return this; }

    public IssueBuilder WithFailingChecks(IEnumerable<FailingCheck> value) { _failingChecks = [.. value]; return this; }

    /// <summary>Records blockers on the issue from detection, which every later state carries forward.</summary>
    public IssueBuilder WithBlockedBy(IEnumerable<int> value) { _blockedBy = [.. value]; return this; }

    /// <summary>The paths the Diff gate reverted in the implement run, which every later state carries forward.</summary>
    public IssueBuilder WithGateRevertedPaths(IEnumerable<string> value) { _gateRevertedPaths = [.. value]; return this; }

    public DetectedIssue Detected()
    {
        DetectedIssue detected = DetectedIssue.Detect(
            _monitoredRepositoryId,
            _issueNumber,
            _title,
            _author,
            _url,
            _labels,
            _detectedAt,
            _kindClassification);

        if (_blockedBy.Count > 0)
        {
            detected.SetBlockedBy(_blockedBy);
        }

        return detected;
    }

    public TriageQueuedIssue TriageQueued() => Detected().QueueTriage(_transitionedAt);

    /// <summary>A new issue waiting untriaged for its <paramref name="blockers"/> to close (ADR 0102).</summary>
    public TriageBlockedIssue TriageBlocked(IReadOnlyList<int> blockers) => Detected().BlockTriage(blockers, _transitionedAt);

    public TriageInProgressIssue TriageInProgress() => TriageQueued().Claim(_workerRunId, _transitionedAt);

    public TriageFailedIssue TriageFailed() =>
        TriageInProgress().MarkFailed(_failureReason, _failureCategory, _failedAt);

    /// <summary>A queued issue that skipped triage: no verdict recorded, its kind as the labels decided.</summary>
    public FreshQueuedIssue FreshQueued() => (FreshQueuedIssue)TriageFailed().SkipTriage(_transitionedAt);

    public BlockedIssue Blocked(IReadOnlyList<int> blockers) => FreshQueued().Block(blockers, _transitionedAt);

    /// <summary>A queued issue triage judged ready as <paramref name="kind"/>.</summary>
    public FreshQueuedIssue FreshQueuedFromTriage(IssueKind kind) =>
        (FreshQueuedIssue)TriageInProgress().MarkReady(new TriageVerdict.Ready(kind, _runStartedAt), [], _transitionedAt);

    /// <summary>A triage run that asked the <see cref="DefaultQuestions"/>: resumes as a re-triage.</summary>
    public AwaitingInputIssue AwaitingInputFromTriage(IssueKind kind) =>
        TriageInProgress().MarkNeedsInput(new TriageVerdict.NeedsInput(kind, DefaultQuestions, _runStartedAt), [], _transitionedAt);

    /// <summary>A triage run that named the blockers of <paramref name="verdict"/>: waits untriaged on them.</summary>
    public TriageBlockedIssue TriageBlockedFromTriage(TriageVerdict.Blocked verdict) =>
        TriageInProgress().MarkBlocked(verdict, _transitionedAt);

    public InProgressIssue InProgress()
    {
        InProgressIssue inProgress = FreshQueued().Claim(_workerRunId, _transitionedAt);
        inProgress.RecordGateRevertedPaths(_gateRevertedPaths);
        return inProgress;
    }

    /// <summary>
    /// Builds a <see cref="ReviewIssue"/>: the checks gate resolved the configured outcome, and the mark-ready step
    /// failed open, so the pull request is not recorded as marked ready (ADR 0120).
    /// </summary>
    public ReviewIssue Review() => MarkReadyPending().ResolveMarkReady(marked: false, _transitionedAt);

    /// <summary>
    /// Builds a <see cref="MarkReadyPendingIssue"/>: the checks gate resolved the configured outcome on the configured
    /// verified head, and Foundry is marking the draft pull request ready before review (ADR 0120).
    /// </summary>
    public MarkReadyPendingIssue MarkReadyPending() =>
        MarkReadyPendingIssue.FromChecksPending(ChecksPending(), _checksOutcome, _verifiedHeadSha, _transitionedAt);

    public RevisionQueuedIssue RevisionQueued() =>
        Review().Revise(_reviewComments, _transitionedAt, _omittedCommentCount, _newestCommentAt);

    /// <summary>A queued revision held by open <paramref name="blockers"/>.</summary>
    public RevisionBlockedIssue RevisionBlocked(IReadOnlyList<int> blockers) => RevisionQueued().Block(blockers, _transitionedAt);

    /// <summary>A continuation queued by Retry after an implement run failed continuably.</summary>
    public ContinuationQueuedIssue ContinuationQueued() => ContinuableFailed().Retry(_transitionedAt);

    /// <summary>A queued continuation held by open <paramref name="blockers"/>.</summary>
    public ContinuationBlockedIssue ContinuationBlocked(IReadOnlyList<int> blockers) =>
        ContinuationQueued().Block(blockers, _transitionedAt);

    public RevisionInProgressIssue RevisionInProgress() => RevisionQueued().Claim(_workerRunId, _transitionedAt);

    public FailedIssue Failed() =>
        InProgress().MarkFailed(_failureReason, _failedAt, _failureCategory);

    public ContinuableFailedIssue ContinuableFailed() =>
        InProgress().MarkContinuableFailed(_branchName, _failureReason, _failureCategory, _failedAt);

    public ContinuableFailedIssue ContinuableFailedFromReview() =>
        ContinuableFailedIssue.FromReview(Review(), _failureReason, _failureCategory, _failedAt);

    public RevisionFailedIssue RevisionFailed() =>
        RevisionInProgress().MarkFailed(_failureReason, _failureCategory, _failedAt);

    /// <summary>An implement run whose publish retries ran out (ADR 0100).</summary>
    public PublishFailedIssue PublishFailed() =>
        InProgress().MarkPublishFailed(_branchName, _failureReason, _failedAt);

    /// <summary>A revision run whose publish retries ran out (ADR 0100).</summary>
    public PublishFailedIssue PublishFailedFromRevision() =>
        RevisionInProgress().MarkPublishFailed(_failureReason, _failedAt);

    /// <summary>An implement run whose publish the Diff gate blocked (#788).</summary>
    public PublishBlockedIssue PublishBlocked() =>
        InProgress().MarkPublishBlocked(_branchName, _failedAt);

    /// <summary>A revision run whose publish the Diff gate blocked (#788).</summary>
    public PublishBlockedIssue PublishBlockedFromRevision() =>
        RevisionInProgress().MarkPublishBlocked(_failedAt);

    /// <summary>An implement run whose work went to <paramref name="sideBranchName"/> for <paramref name="reason"/>.</summary>
    public BranchDivergedIssue BranchDiverged(
        string sideBranchName = "feat/1-test-run-1",
        BranchDivergenceReason reason = BranchDivergenceReason.BranchMoved) =>
        InProgress().MarkBranchDiverged(_branchName, sideBranchName, reason, pullRequestUrl: null, _transitionedAt);

    /// <summary>A revision run whose work went to <paramref name="sideBranchName"/> for <paramref name="reason"/>.</summary>
    public BranchDivergedIssue BranchDivergedFromRevision(
        string sideBranchName = "feat/1-test-run-1",
        BranchDivergenceReason reason = BranchDivergenceReason.BranchMoved) =>
        RevisionInProgress().MarkBranchDiverged(sideBranchName, reason, _transitionedAt);

    public RebasePendingIssue RebasePending() =>
        InProgress().MarkRebasePending(_branchName, _pullRequestUrl, _feedbackCutoffAt, _transitionedAt);

    public RebasePendingIssue RebasePendingFromRevision() => RevisionInProgress().MarkRebasePending(_runStartedAt, _transitionedAt);

    /// <summary>
    /// Builds a <see cref="RebasePendingIssue"/> that has already dispatched <paramref name="conflicts"/>
    /// consecutive conflict-resolution revisions (RebaseConflictAttempts = <paramref name="conflicts"/>).
    /// </summary>
    public RebasePendingIssue RebasePendingAfterConflicts(int conflicts)
    {
        RebasePendingIssue rebasePending = RebasePending();
        for (int i = 0; i < conflicts; i++)
        {
            rebasePending = rebasePending.ResolveConflict(_transitionedAt).Claim(_workerRunId, _transitionedAt).MarkRebasePending(_runStartedAt, _transitionedAt);
        }

        return rebasePending;
    }

    public ChecksPendingIssue ChecksPending() => RebasePending().MarkChecksPending(_rebaseOutcome, _transitionedAt);

    /// <summary>
    /// Builds a <see cref="MergePendingIssue"/>: the checks gate passed on a repository that opted in to Merge When
    /// Checks Pass, pinned to the configured verified head (<see cref="WithVerifiedHeadSha"/>).
    /// </summary>
    public MergePendingIssue MergePending() =>
        (MergePendingIssue)ChecksPending().ResolveVerdict(
            new ChecksOutcome.Passed(),
            autoMerge: true,
            reviewPullRequests: false,
            _verifiedHeadSha,
            _transitionedAt);

    /// <summary>
    /// Builds a <see cref="ReviewQueuedIssue"/> (ADR 0113): the checks gate resolved the configured outcome
    /// (<see cref="WithChecksOutcome"/>, passed by default) on a repository with Review Pull Requests on, reviewing the
    /// configured verified head; <see cref="WithAutoMerge"/> sets the repository's Merge When Checks Pass.
    /// </summary>
    public ReviewQueuedIssue ReviewQueued() =>
        (ReviewQueuedIssue)ChecksPending().ResolveVerdict(
            _checksOutcome,
            _autoMerge,
            reviewPullRequests: true,
            _verifiedHeadSha,
            _transitionedAt);

    public ReviewInProgressIssue ReviewInProgress() => ReviewQueued().Claim(_workerRunId, _transitionedAt);

    /// <summary>Builds a findings fix (ADR 0113): the review of <see cref="ReviewInProgress"/> requested changes.</summary>
    public RevisionQueuedIssue RevisionQueuedFromReviewFindings() =>
        (RevisionQueuedIssue)ReviewInProgress().ResolveVerdict(
            ReviewVerdictOutcome.ChangesRequested,
            patchId: null,
            new RevisionTrigger.ReviewFindings([], [], ReviewTestsAssessment.Missing, "No test covers the change."),
            _transitionedAt);

    /// <summary>
    /// Builds a <see cref="ReviewIssue"/> whose review failed open (ADR 0113): the review run of
    /// <see cref="ReviewInProgress"/> failed with <c>verdict_invalid</c>, which is never retried automatically, and its
    /// Before Ready rebase found the branch up to date (ADR 0128), and the mark-ready step failed open (ADR 0120).
    /// </summary>
    public ReviewIssue ReviewSkipped() =>
        ((MarkReadyPendingIssue)RebasePendingBeforeReadyFromSkippedReview()
            .ResolveRebase(new RebaseOutcome.UpToDate(), _transitionedAt))
            .ResolveMarkReady(marked: false, _transitionedAt);

    /// <summary>
    /// Builds a Before Ready <see cref="RebasePendingIssue"/> (ADR 0128) whose review failed open: the review run of
    /// <see cref="ReviewInProgress"/> failed with <c>verdict_invalid</c>, which is never retried automatically.
    /// </summary>
    public RebasePendingIssue RebasePendingBeforeReadyFromSkippedReview() =>
        (RebasePendingIssue)ReviewInProgress().MarkRunFailed(
            _failureReason,
            FailureCategory.VerdictInvalid,
            consecutiveAutoRetryableFailures: 0,
            _failedAt);

    /// <summary>
    /// Builds a Before Ready <see cref="RebasePendingIssue"/> (ADR 0128): the checks gate read the configured outcome
    /// (<see cref="WithChecksOutcome"/>, passed by default) on the configured verified head, with Review Pull Requests
    /// and Merge When Checks Pass off.
    /// </summary>
    public RebasePendingIssue RebasePendingBeforeReady() =>
        (RebasePendingIssue)ChecksPending().ResolveVerdict(
            _checksOutcome,
            autoMerge: false,
            reviewPullRequests: false,
            _verifiedHeadSha,
            _transitionedAt);

    /// <summary>Builds a <see cref="ReviewFailedIssue"/>: the review run failed transiently on its first attempt.</summary>
    public ReviewFailedIssue ReviewFailed() =>
        (ReviewFailedIssue)ReviewInProgress().MarkRunFailed(
            _failureReason,
            FailureCategory.TransientApiError,
            consecutiveAutoRetryableFailures: 1,
            _failedAt);

    /// <summary>
    /// Builds a <see cref="RebasePendingIssue"/> catching up (ADR 0111): the merge-pending issue's merge was refused
    /// because it fell behind, and it heads the catch-up queue.
    /// </summary>
    public RebasePendingIssue RebasePendingForCatchUp() => MergePending().CatchUp(_transitionedAt);

    public ChecksPendingIssue ChecksPendingFromRevision() => RebasePendingFromRevision().MarkChecksPending(_rebaseOutcome, _transitionedAt);

    /// <summary>
    /// Builds a <see cref="ChecksPendingIssue"/> that arrived via a FixChecks revision dispatch
    /// (i.e., ChecksFixAttempts = 1). Used to test the second-attempt code path in FixChecks scenarios.
    /// </summary>
    public ChecksPendingIssue ChecksPendingFromFixChecks() =>
        ChecksPending().FixChecks(_failingChecks, _transitionedAt).Claim(_workerRunId, _transitionedAt).MarkRebasePending(_runStartedAt, _transitionedAt).MarkChecksPending(_rebaseOutcome, _transitionedAt);

    /// <summary>
    /// Builds a <see cref="ChecksPendingIssue"/> that has exhausted all FixChecks dispatch
    /// attempts (ChecksFixAttempts = <see cref="ChecksPendingIssue.ChecksMaxFixPushes"/> = 2).
    /// At the cap, a <c>still_failing</c> verdict transitions to <see cref="ReviewIssue"/> rather
    /// than dispatching another fix revision.
    /// </summary>
    public ChecksPendingIssue ChecksPendingAtCap() =>
        ChecksPendingFromFixChecks().FixChecks(_failingChecks, _transitionedAt).Claim(_workerRunId, _transitionedAt).MarkRebasePending(_runStartedAt, _transitionedAt).MarkChecksPending(_rebaseOutcome, _transitionedAt);

    public UnchangedIssue Unchanged() => InProgress().MarkUnchanged(_transitionedAt);

    public CompletedIssue Completed() => Review().ReactToProviderIssueClosed(pullRequestMerged: false, _completedAt)!;

    /// <summary>A completed issue whose pull request merged.</summary>
    public CompletedIssue Merged() => Review().ReactToProviderIssueClosed(pullRequestMerged: true, _completedAt)!;

    /// <summary>A completed issue whose pull request merged, after triage judged it ready as <paramref name="kind"/>.</summary>
    public CompletedIssue MergedFromTriage(IssueKind kind) =>
        ((MarkReadyPendingIssue)FreshQueuedFromTriage(kind)
            .Claim(_workerRunId, _transitionedAt)
            .MarkRebasePending(_branchName, _pullRequestUrl, _feedbackCutoffAt, _transitionedAt)
            .MarkChecksPending(_rebaseOutcome, _transitionedAt)
            .ToReview(_checksOutcome, _verifiedHeadSha, _transitionedAt))
            .ResolveMarkReady(marked: false, _transitionedAt)
            .ReactToProviderIssueClosed(pullRequestMerged: true, _completedAt)!;

    /// <summary>The default questions an awaiting-input terminal asks.</summary>
    public static IReadOnlyList<InputQuestion> DefaultQuestions { get; } =
        [StructuredQuestionBuilder.Build()];

    /// <summary>An implement run that opened a pull request and then asked: resumes as a revision.</summary>
    public AwaitingInputIssue AwaitingInput() =>
        InProgress().MarkAwaitingInput(_branchName, _pullRequestUrl, branchHasCommits: true, DefaultQuestions, _runStartedAt, _transitionedAt);

    /// <summary>An implement run that asked without opening a pull request: resumes as a continuation or fresh.</summary>
    public AwaitingInputIssue AwaitingInputWithoutPullRequest(bool branchHasCommits) =>
        InProgress().MarkAwaitingInput(_branchName, pullRequestUrl: null, branchHasCommits, DefaultQuestions, _runStartedAt, _transitionedAt);

    /// <summary>An awaiting-input issue whose questions were posted at <paramref name="postedAt"/>.</summary>
    public AwaitingInputIssue AwaitingInputPosted(DateTimeOffset postedAt, bool withPullRequest = true)
    {
        AwaitingInputIssue awaiting = withPullRequest ? AwaitingInput() : AwaitingInputWithoutPullRequest(branchHasCommits: true);
        awaiting.RecordQuestionPosted(commentId: 1001, postedAt, commentUrl: null);
        return awaiting;
    }
}
