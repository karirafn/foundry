using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;

namespace Foundry.Modules.Issues.Domain.Entities.States;

/// <summary>
/// Foundry finished its work on the issue and is marking its draft pull request ready (ADR 0120): the issue reaches
/// <see cref="ReviewIssue"/> only once Monitoring's mark-ready step reports the result, so <c>review</c> never stands
/// for a draft. It carries everything <see cref="ReviewIssue"/> does, unchanged, so a person's push or comment in the
/// seconds spent here is handled once in review against the same feedback cutoff and Verified Head.
/// </summary>
public sealed class MarkReadyPendingIssue : Issue
{
    public override IssueStage Stage => IssueStage.Merge;

    internal override IssueClosedReaction IssueClosedReaction => new IssueClosedReaction.Complete(Complete);

    internal override PullRequestClosedReaction PullRequestClosedReaction => new PullRequestClosedReaction.Fail(Fail);

    public override bool NeedsAction => false;

    public override bool AwaitsDispatch => false;

    public override bool WaitsOnBlockers => false;

    // The same outcome explains the stay here as the review it leads to.
    public override string? TransitionCause => ReviewOutcome?.Discriminator ?? MergeOutcome?.Discriminator ?? ChecksOutcome.Discriminator;

    public override TimeBucket TimeBucket => TimeBucket.FoundryCode;

    public override IssueLifecycleStep LifecycleStep => IssueLifecycleStep.MarkReady;

    public override RunKind? RunKind => null;

    // Private parameterless constructor for EF Core materialization.
    private MarkReadyPendingIssue()
    {
    }

    private MarkReadyPendingIssue(IssueId id, DateTimeOffset enteredStateAt) : base(id, enteredStateAt)
    {
    }

    public WorkerRunId WorkerRunId { get; private set; }

    public string BranchName { get; private set; } = string.Empty;

    public string PullRequestUrl { get; private set; } = string.Empty;

    public override string? LinkedPullRequestUrl => NullIfEmpty(PullRequestUrl);

    public DateTimeOffset FeedbackCutoffAt { get; private set; }

    public int RebaseConflictAttempts { get; private set; }

    public ChecksOutcome ChecksOutcome { get; private set; } = new ChecksOutcome.Passed();

    /// <summary>The rebase outcome the issue enters review with; see <see cref="ReviewIssue.RebaseOutcome"/>.</summary>
    public RebaseOutcome? RebaseOutcome { get; private set; }

    /// <summary>The Verified Head the issue enters review with; see <see cref="ReviewIssue.VerifiedHeadSha"/>.</summary>
    public string? VerifiedHeadSha { get; private set; }

    /// <summary>Why Foundry did not merge the pull request itself; see <see cref="ReviewIssue.MergeOutcome"/>.</summary>
    public MergeOutcome? MergeOutcome { get; private set; }

    /// <summary>Why the review step did not judge the pull request; see <see cref="ReviewIssue.ReviewOutcome"/>.</summary>
    public ReviewOutcome? ReviewOutcome { get; private set; }

    /// <summary>The Merge When Checks Pass the review step carried; see <see cref="ReviewIssue.AutoMerge"/>.</summary>
    public bool AutoMerge { get; private set; }

    internal static MarkReadyPendingIssue FromChecksPending(
        ChecksPendingIssue source,
        ChecksOutcome checksOutcome,
        string? verifiedHeadSha,
        DateTimeOffset transitionedAt)
    {
        MarkReadyPendingIssue pending = new(source.Id, transitionedAt);
        pending.CopySharedPropertiesFrom(source);
        pending.WorkerRunId = source.WorkerRunId;
        pending.BranchName = source.BranchName;
        pending.PullRequestUrl = source.PullRequestUrl;
        pending.FeedbackCutoffAt = source.FeedbackCutoffAt;
        pending.ChecksOutcome = checksOutcome;
        pending.RebaseOutcome = source.RebaseOutcome;
        pending.RebaseConflictAttempts = source.RebaseConflictAttempts;
        pending.VerifiedHeadSha = verifiedHeadSha;
        return pending;
    }

    /// <summary>A failed catch-up rebase; the fields match <see cref="ReviewIssue.FromFailedCatchUp"/>.</summary>
    internal static MarkReadyPendingIssue FromFailedCatchUp(
        RebasePendingIssue source,
        RebaseOutcome rebaseOutcome,
        DateTimeOffset transitionedAt)
    {
        MarkReadyPendingIssue pending = new(source.Id, transitionedAt);
        pending.CopySharedPropertiesFrom(source);
        pending.WorkerRunId = source.WorkerRunId;
        pending.BranchName = source.BranchName;
        pending.PullRequestUrl = source.PullRequestUrl;
        pending.FeedbackCutoffAt = source.FeedbackCutoffAt;
        pending.ChecksOutcome = new ChecksOutcome.Passed();
        pending.RebaseOutcome = rebaseOutcome;
        pending.RebaseConflictAttempts = source.RebaseConflictAttempts;
        pending.VerifiedHeadSha = source.CatchUpHeadSha;
        pending.MergeOutcome = new MergeOutcome.Skipped(MergeSkipReasons.CatchUpFailed);
        return pending;
    }

    /// <summary>A resolved Before Ready rebase; the fields match <see cref="ReviewIssue.FromBeforeReady"/>.</summary>
    internal static MarkReadyPendingIssue FromBeforeReady(
        RebasePendingIssue source,
        RebaseOutcome rebaseOutcome,
        DateTimeOffset transitionedAt)
    {
        MarkReadyPendingIssue pending = new(source.Id, transitionedAt);
        pending.CopySharedPropertiesFrom(source);
        pending.WorkerRunId = source.WorkerRunId;
        pending.BranchName = source.BranchName;
        pending.PullRequestUrl = source.PullRequestUrl;
        pending.FeedbackCutoffAt = source.FeedbackCutoffAt;
        pending.ChecksOutcome = source.ChecksOutcome
            ?? throw new InvalidOperationException("A before-ready rebase carries the checks verdict it enters review with.");
        pending.RebaseOutcome = rebaseOutcome;
        pending.RebaseConflictAttempts = rebaseOutcome is RebaseOutcome.UpToDate ? 0 : source.RebaseConflictAttempts;
        pending.VerifiedHeadSha = source.VerifiedHeadSha;
        pending.ReviewOutcome = source.ReviewOutcome;
        pending.AutoMerge = source.AutoMerge;
        return pending;
    }

    /// <summary>A review that goes to a person as it stands; the fields match <see cref="ReviewIssue.FromReviewInProgress"/>.</summary>
    internal static MarkReadyPendingIssue FromReviewInProgress(
        ReviewInProgressIssue source,
        DateTimeOffset transitionedAt)
    {
        MarkReadyPendingIssue pending = new(source.Id, transitionedAt);
        pending.CopySharedPropertiesFrom(source);
        pending.WorkerRunId = source.WorkerRunId;
        pending.BranchName = source.BranchName;
        pending.PullRequestUrl = source.PullRequestUrl;
        pending.FeedbackCutoffAt = source.FeedbackCutoffAt;
        pending.ChecksOutcome = source.ChecksOutcome;
        pending.RebaseOutcome = source.RebaseOutcome;
        pending.RebaseConflictAttempts = source.RebaseConflictAttempts;
        pending.VerifiedHeadSha = source.ReviewedCommit;
        pending.AutoMerge = source.AutoMerge;
        return pending;
    }

    /// <summary>A merge that failed open; the fields match <see cref="ReviewIssue.FromMergePending"/>.</summary>
    internal static MarkReadyPendingIssue FromMergePending(
        MergePendingIssue source,
        MergeOutcome mergeOutcome,
        DateTimeOffset transitionedAt)
    {
        MarkReadyPendingIssue pending = new(source.Id, transitionedAt);
        pending.CopySharedPropertiesFrom(source);
        pending.WorkerRunId = source.WorkerRunId;
        pending.BranchName = source.BranchName;
        pending.PullRequestUrl = source.PullRequestUrl;
        pending.FeedbackCutoffAt = source.FeedbackCutoffAt;
        pending.ChecksOutcome = source.ChecksOutcome;
        pending.RebaseOutcome = source.RebaseOutcome;
        pending.RebaseConflictAttempts = source.RebaseConflictAttempts;
        pending.VerifiedHeadSha = source.HeadSha;
        pending.MergeOutcome = mergeOutcome;
        return pending;
    }

    /// <summary>
    /// Monitoring's mark-ready step resolved: the issue goes on to review either way. When <paramref name="marked"/>,
    /// the pull request now reads non-draft and is recorded as marked ready; otherwise the step failed open after its
    /// bounded retries and the pull request goes to review still a draft.
    /// </summary>
    public ReviewIssue ResolveMarkReady(bool marked, DateTimeOffset transitionedAt)
    {
        if (marked)
        {
            RecordPullRequestMarkedReady(PullRequestUrl);
        }

        ReviewIssue review = ReviewIssue.FromMarkReadyPending(this, transitionedAt);
        AddDomainEvent(new Events.IssueInReview(Id, MonitoredRepositoryId, IssueNumber));
        return review;
    }

    private CompletedIssue Complete(DateTimeOffset completedAt)
    {
        CompletedIssue completed = CompletedIssue.FromMarkReadyPending(this, completedAt);
        AddDomainEvent(new Events.IssueCompleted(Id, MonitoredRepositoryId));
        return completed;
    }

    private ContinuableFailedIssue Fail(string failureReason, FailureCategory failureCategory, DateTimeOffset failedAt)
    {
        ContinuableFailedIssue failed = ContinuableFailedIssue.FromMarkReadyPending(
            this,
            failureReason,
            failureCategory,
            failedAt);
        AddDomainEvent(new Events.IssueContinuableFailed(Id, MonitoredRepositoryId));
        return failed;
    }

    /// <summary>
    /// The issue's spec was rewritten since its last triage (ADR 0125): it goes back to triage holding its branch and
    /// pull request, as from review.
    /// </summary>
    public TriageQueuedIssue RetriageRewrittenSpec(DateTimeOffset transitionedAt)
    {
        TriageQueuedIssue queued = TriageQueuedIssue.HoldingOpenWork(
            this,
            OpenWork.Of(BranchName, PullRequestUrl),
            transitionedAt);
        AddDomainEvent(new Events.IssueTriageQueued(Id, MonitoredRepositoryId));
        return queued;
    }
}
