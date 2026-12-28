using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Workers.Contracts;

using FailureCategoryVO = Foundry.Modules.Workers.Contracts.FailureCategory;

namespace Foundry.Modules.Issues.Domain.Entities.States;

/// <summary>
/// A worker run left an open pull request, or a merge was refused because the pull request fell behind (ADR 0111),
/// and Foundry is rebasing its branch onto the default branch
/// through the Publisher (ADR 0087). The issue leaves this state for checks-pending once the rebase step
/// resolves a <see cref="RebaseOutcome"/>, so no checks verdict is ever read against the pre-rebase head. A pull request
/// a person could merge as it stands also passes through here before it enters review (ADR 0128).
/// </summary>
public sealed class RebasePendingIssue : Issue
{
    public override IssueStage Stage => IssueStage.Implement;

    internal override IssueClosedReaction IssueClosedReaction => new IssueClosedReaction.Complete(Complete);

    internal override PullRequestClosedReaction PullRequestClosedReaction => new PullRequestClosedReaction.Fail(Fail);

    public override bool NeedsAction => false;

    public override bool AwaitsDispatch => false;

    public override bool WaitsOnBlockers => false;

    public override string? TransitionCause => Reason.Discriminator;

    public override TimeBucket TimeBucket => TimeBucket.FoundryCode;

    public override IssueLifecycleStep LifecycleStep => IssueLifecycleStep.Rebase;

    public override RunKind? RunKind => null;

    /// <summary>
    /// Maximum number of consecutive <see cref="RevisionTrigger.RebaseConflict"/> revisions Foundry dispatches before a
    /// further conflict fails open to checks-pending with <see cref="RebaseOutcome.Conflict"/>.
    /// </summary>
    public const int MaxRebaseConflictAttempts = 2;

    // Private parameterless constructor for EF Core materialization.
    private RebasePendingIssue()
    {
    }

    private RebasePendingIssue(IssueId id, DateTimeOffset enteredStateAt) : base(id, enteredStateAt)
    {
    }

    public WorkerRunId WorkerRunId { get; private set; }

    public string BranchName { get; private set; } = string.Empty;

    public string PullRequestUrl { get; private set; } = string.Empty;

    public override string? LinkedPullRequestUrl => NullIfEmpty(PullRequestUrl);

    public DateTimeOffset EnteredRebasePendingAt { get; private set; }

    public DateTimeOffset FeedbackCutoffAt { get; private set; }

    /// <summary>
    /// Consecutive rebase conflicts that dispatched a conflict-resolution revision. Reset by a successful sync
    /// (<see cref="RebaseOutcome.UpToDate"/> or <see cref="RebaseOutcome.Rebased"/>); left unchanged by
    /// <see cref="RebaseOutcome.Disabled"/> and <see cref="RebaseOutcome.Skipped"/>.
    /// </summary>
    public int RebaseConflictAttempts { get; private set; }

    /// <summary>
    /// Why the branch is rebasing. <see cref="RebasePendingReason.AfterRun"/> for rows written before the reason
    /// existed.
    /// </summary>
    public RebasePendingReason Reason { get; private set; } = new RebasePendingReason.AfterRun();

    /// <summary>
    /// For a <see cref="RebasePendingReason.CatchUp"/> rebase, the head commit the refused merge was pinned to; a
    /// catch-up that fails sends the issue to review verified at that head. <see langword="null"/> otherwise.
    /// </summary>
    public string? CatchUpHeadSha { get; private set; }

    /// <summary>
    /// The head commit a checks retry is owed for, carried to the checks gate: a failed-checks fix run found nothing
    /// to push on it. <see langword="null"/> when no retry is owed.
    /// </summary>
    public string? OwedChecksRetryHeadSha { get; private set; }

    /// <summary>
    /// For a <see cref="RebasePendingReason.BeforeReady"/> rebase, the checks verdict the pull request reached review
    /// with, handed to <see cref="ReviewIssue"/>. <see langword="null"/> for every other reason.
    /// </summary>
    public ChecksOutcome? ChecksOutcome { get; private set; }

    /// <summary>
    /// For a <see cref="RebasePendingReason.BeforeReady"/> rebase, why the review step did not judge the pull request
    /// (<see cref="ValueObjects.ReviewOutcome.Skipped"/> when its run failed open); <see langword="null"/> otherwise.
    /// </summary>
    public ReviewOutcome? ReviewOutcome { get; private set; }

    /// <summary>
    /// For a <see cref="RebasePendingReason.BeforeReady"/> rebase, the head the checks verdict or the review judged,
    /// handed to <see cref="ReviewIssue"/> as its Verified Head. <see langword="null"/> for every other reason.
    /// </summary>
    public string? VerifiedHeadSha { get; private set; }

    /// <summary>
    /// For a <see cref="RebasePendingReason.BeforeReady"/> rebase from the review step, the repository's Merge When
    /// Checks Pass the review carried, kept for Retry review. False otherwise.
    /// </summary>
    public bool AutoMerge { get; private set; }

    internal static RebasePendingIssue FromInProgress(
        InProgressIssue source,
        string branchName,
        string pullRequestUrl,
        DateTimeOffset feedbackCutoffAt,
        RebasePendingReason.AfterRun reason,
        DateTimeOffset transitionedAt)
    {
        RebasePendingIssue rebasePending = new(source.Id, transitionedAt);
        rebasePending.CopySharedPropertiesFrom(source);
        rebasePending.WorkerRunId = source.WorkerRunId;
        rebasePending.BranchName = branchName;
        rebasePending.PullRequestUrl = pullRequestUrl;
        rebasePending.EnteredRebasePendingAt = DateTimeOffset.UtcNow;
        rebasePending.FeedbackCutoffAt = feedbackCutoffAt;
        rebasePending.ResetChecksFixAttempts();
        rebasePending.ResetBeforeReadyRounds();
        rebasePending.RebaseConflictAttempts = 0;
        rebasePending.Reason = reason;
        return rebasePending;
    }

    internal static RebasePendingIssue FromRevisionInProgress(
        RevisionInProgressIssue source,
        RebasePendingReason.AfterRun reason,
        DateTimeOffset feedbackCutoffAt,
        bool exhaustChecksFixAttempts,
        string? owedChecksRetryHeadSha,
        DateTimeOffset transitionedAt)
    {
        RebasePendingIssue rebasePending = new(source.Id, transitionedAt);
        rebasePending.CopySharedPropertiesFrom(source);
        rebasePending.WorkerRunId = source.WorkerRunId;
        rebasePending.BranchName = source.BranchName;
        rebasePending.PullRequestUrl = source.PullRequestUrl;
        rebasePending.EnteredRebasePendingAt = DateTimeOffset.UtcNow;
        rebasePending.FeedbackCutoffAt = feedbackCutoffAt;
        rebasePending.RebaseConflictAttempts = source.RebaseConflictAttempts;
        rebasePending.Reason = reason;
        if (exhaustChecksFixAttempts)
        {
            rebasePending.ExhaustChecksFixAttempts();
        }

        rebasePending.OwedChecksRetryHeadSha = owedChecksRetryHeadSha;
        return rebasePending;
    }

    /// <summary>
    /// The merge-pending issue is the head of its repository's catch-up queue (ADR 0111): its branch rebases onto
    /// the default branch, then its checks run again before it merges. The catch-up starts the checks fix budget
    /// over, so a red verdict after the catch-up gets a fresh fix budget.
    /// </summary>
    internal static RebasePendingIssue FromMergePendingCatchUp(MergePendingIssue source, DateTimeOffset transitionedAt)
    {
        RebasePendingIssue rebasePending = new(source.Id, transitionedAt);
        rebasePending.CopySharedPropertiesFrom(source);
        rebasePending.WorkerRunId = source.WorkerRunId;
        rebasePending.BranchName = source.BranchName;
        rebasePending.PullRequestUrl = source.PullRequestUrl;
        rebasePending.EnteredRebasePendingAt = transitionedAt;
        rebasePending.FeedbackCutoffAt = source.FeedbackCutoffAt;
        rebasePending.ResetChecksFixAttempts();
        rebasePending.RebaseConflictAttempts = source.RebaseConflictAttempts;
        rebasePending.Reason = new RebasePendingReason.CatchUp();
        rebasePending.CatchUpHeadSha = source.HeadSha;
        return rebasePending;
    }

    /// <summary>
    /// The review step handed over a pull request a person could merge (approved, approved for a person, or a review
    /// that failed open with <paramref name="reviewOutcome"/>): it rebases before it is marked ready (ADR 0128).
    /// </summary>
    internal static RebasePendingIssue FromReviewInProgress(
        ReviewInProgressIssue source,
        ReviewOutcome? reviewOutcome,
        DateTimeOffset transitionedAt)
    {
        RebasePendingIssue rebasePending = EnterBeforeReady(source, transitionedAt);
        rebasePending.WorkerRunId = source.WorkerRunId;
        rebasePending.BranchName = source.BranchName;
        rebasePending.PullRequestUrl = source.PullRequestUrl;
        rebasePending.FeedbackCutoffAt = source.FeedbackCutoffAt;
        rebasePending.RebaseConflictAttempts = source.RebaseConflictAttempts;
        rebasePending.ChecksOutcome = source.ChecksOutcome;
        rebasePending.ReviewOutcome = reviewOutcome;
        rebasePending.VerifiedHeadSha = source.ReviewedCommit;
        rebasePending.AutoMerge = source.AutoMerge;
        return rebasePending;
    }

    /// <summary>
    /// The checks gate read a green or check-less verdict on <paramref name="headSha"/> that goes to a person without
    /// a review run: the pull request rebases before it is marked ready (ADR 0128).
    /// </summary>
    internal static RebasePendingIssue FromChecksPending(
        ChecksPendingIssue source,
        ChecksOutcome checksOutcome,
        string headSha,
        DateTimeOffset transitionedAt)
    {
        RebasePendingIssue rebasePending = EnterBeforeReady(source, transitionedAt);
        rebasePending.WorkerRunId = source.WorkerRunId;
        rebasePending.BranchName = source.BranchName;
        rebasePending.PullRequestUrl = source.PullRequestUrl;
        rebasePending.FeedbackCutoffAt = source.FeedbackCutoffAt;
        rebasePending.RebaseConflictAttempts = source.RebaseConflictAttempts;
        rebasePending.ChecksOutcome = checksOutcome;
        rebasePending.VerifiedHeadSha = headSha;
        return rebasePending;
    }

    private static RebasePendingIssue EnterBeforeReady(Issue source, DateTimeOffset transitionedAt)
    {
        RebasePendingIssue rebasePending = new(source.Id, transitionedAt);
        rebasePending.CopySharedPropertiesFrom(source);
        rebasePending.EnteredRebasePendingAt = transitionedAt;
        rebasePending.Reason = new RebasePendingReason.BeforeReady(
            CheckOnly: source.BeforeReadyRounds >= MaxBeforeReadyRounds);
        return rebasePending;
    }

    /// <summary>
    /// Applies the rebase step's <paramref name="rebaseOutcome"/>:
    /// <list type="bullet">
    /// <item>A <see cref="RebaseOutcome.Conflict"/> below <see cref="MaxRebaseConflictAttempts"/> queues a
    /// conflict-resolution revision, whatever the <see cref="Reason"/>.</item>
    /// <item>A <see cref="RebasePendingReason.CatchUp"/> rebase that did not bring the branch up to date
    /// (<see cref="RebaseOutcome.Skipped"/>, <see cref="RebaseOutcome.Disabled"/>, or a conflict at the cap) goes to
    /// review as <c>skipped(catch_up_failed)</c>: without the rebase the merge would be refused again.</item>
    /// <item>A <see cref="RebasePendingReason.BeforeReady"/> rebase that did not rebase the branch
    /// (<see cref="RebaseOutcome.UpToDate"/>, <see cref="RebaseOutcome.Disabled"/>, <see cref="RebaseOutcome.Skipped"/>,
    /// or a conflict at the cap) enters review recording that outcome (ADR 0128).</item>
    /// <item>Anything else moves on to the checks gate; an <see cref="RebasePendingReason.AfterRun"/> conflict at the
    /// cap fails open there.</item>
    /// </list>
    /// A <see cref="RebasePendingReason.BeforeReady"/> rebase spends one of <see cref="Issue.MaxBeforeReadyRounds"/> on
    /// every outcome except <see cref="RebaseOutcome.UpToDate"/>.
    /// </summary>
    public Issue ResolveRebase(RebaseOutcome rebaseOutcome, DateTimeOffset transitionedAt)
    {
        if (rebaseOutcome is RebaseOutcome.Conflict && RebaseConflictAttempts < MaxRebaseConflictAttempts)
        {
            return ResolveConflict(transitionedAt);
        }

        if (Reason is RebasePendingReason.CatchUp && !IsSynced(rebaseOutcome))
        {
            return FailCatchUp(rebaseOutcome, transitionedAt);
        }

        if (Reason is RebasePendingReason.BeforeReady && rebaseOutcome is not RebaseOutcome.Rebased)
        {
            return EnterReview(rebaseOutcome, transitionedAt);
        }

        return MarkChecksPending(rebaseOutcome, transitionedAt);
    }

    /// <summary>
    /// The rebase conflicted: queues a <see cref="RevisionTrigger.RebaseConflict"/> revision and counts the attempt.
    /// </summary>
    public RevisionQueuedIssue ResolveConflict(DateTimeOffset transitionedAt)
    {
        if (RebaseConflictAttempts >= MaxRebaseConflictAttempts)
        {
            throw new InvalidOperationException(
                $"Rebase conflict attempts ({RebaseConflictAttempts}) already reached the cap ({MaxRebaseConflictAttempts}).");
        }

        SpendBeforeReadyRound(new RebaseOutcome.Conflict());
        RevisionQueuedIssue revisionQueued = RevisionQueuedIssue.FromRebaseConflict(this, transitionedAt);
        AddDomainEvent(new Events.IssueRevisionQueued(Id, MonitoredRepositoryId));
        return revisionQueued;
    }

    /// <summary>
    /// A catch-up rebase could not bring the branch up to date: the issue waits in review with its checks passed,
    /// the merge recorded as <c>skipped(catch_up_failed)</c> and the rebase's own outcome kept.
    /// </summary>
    private Issue FailCatchUp(RebaseOutcome rebaseOutcome, DateTimeOffset transitionedAt)
    {
        if (!IsPullRequestMarkedReady)
        {
            MarkReadyPendingIssue pending = MarkReadyPendingIssue.FromFailedCatchUp(this, rebaseOutcome, transitionedAt);
            AddDomainEvent(new Events.IssueMarkReadyPending(Id, MonitoredRepositoryId, IssueNumber));
            return pending;
        }

        ReviewIssue review = ReviewIssue.FromFailedCatchUp(this, rebaseOutcome, transitionedAt);
        AddDomainEvent(new Events.IssueInReview(Id, MonitoredRepositoryId, IssueNumber));
        return review;
    }

    /// <summary>
    /// A Before Ready rebase left the branch as it was: the pull request enters review with the verdicts and head it
    /// reached this state with, and the rebase's own outcome.
    /// </summary>
    private Issue EnterReview(RebaseOutcome rebaseOutcome, DateTimeOffset transitionedAt)
    {
        SpendBeforeReadyRound(rebaseOutcome);
        if (!IsPullRequestMarkedReady)
        {
            MarkReadyPendingIssue pending = MarkReadyPendingIssue.FromBeforeReady(this, rebaseOutcome, transitionedAt);
            AddDomainEvent(new Events.IssueMarkReadyPending(Id, MonitoredRepositoryId, IssueNumber));
            return pending;
        }

        ReviewIssue review = ReviewIssue.FromBeforeReady(this, rebaseOutcome, transitionedAt);
        AddDomainEvent(new Events.IssueInReview(Id, MonitoredRepositoryId, IssueNumber));
        return review;
    }

    // Applied before the next state copies the shared properties, so that state carries the spent round.
    private void SpendBeforeReadyRound(RebaseOutcome rebaseOutcome)
    {
        if (Reason is RebasePendingReason.BeforeReady && rebaseOutcome is not RebaseOutcome.UpToDate)
        {
            RecordBeforeReadyRound();
        }
    }

    private static bool IsSynced(RebaseOutcome rebaseOutcome) =>
        rebaseOutcome is RebaseOutcome.UpToDate or RebaseOutcome.Rebased;

    /// <summary>
    /// The rebase step resolved with <paramref name="rebaseOutcome"/>: the issue moves on to the checks gate,
    /// which now reads checks against the (possibly rebased) head. A catch-up only moves on once its branch is up
    /// to date.
    /// </summary>
    public ChecksPendingIssue MarkChecksPending(RebaseOutcome rebaseOutcome, DateTimeOffset transitionedAt)
    {
        if (Reason is RebasePendingReason.CatchUp && !IsSynced(rebaseOutcome))
        {
            throw new InvalidOperationException(
                $"A catch-up rebase that resolved '{rebaseOutcome.Discriminator}' goes to review, not to the checks gate.");
        }

        if (Reason is RebasePendingReason.BeforeReady && rebaseOutcome is not RebaseOutcome.Rebased)
        {
            throw new InvalidOperationException(
                $"A before-ready rebase that resolved '{rebaseOutcome.Discriminator}' goes to review, not to the checks gate.");
        }

        SpendBeforeReadyRound(rebaseOutcome);

        ChecksPendingIssue checksPending = ChecksPendingIssue.FromRebasePending(this, rebaseOutcome, transitionedAt);
        AddDomainEvent(new Events.IssueChecksPending(
            Id,
            MonitoredRepositoryId,
            checksPending.IssueNumber,
            checksPending.EnteredChecksPendingAt));
        return checksPending;
    }

    private CompletedIssue Complete(DateTimeOffset completedAt)
    {
        CompletedIssue completed = CompletedIssue.FromRebasePending(this, completedAt);
        AddDomainEvent(new Events.IssueCompleted(Id, MonitoredRepositoryId));
        return completed;
    }

    private ContinuableFailedIssue Fail(
        string failureReason,
        FailureCategoryVO failureCategory,
        DateTimeOffset failedAt)
    {
        ContinuableFailedIssue failed = ContinuableFailedIssue.FromRebasePending(
            this,
            failureReason,
            failureCategory,
            failedAt);
        AddDomainEvent(new Events.IssueContinuableFailed(Id, MonitoredRepositoryId));
        return failed;
    }
}
