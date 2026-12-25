using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Workers.Contracts;

namespace Foundry.Modules.Issues.Domain.Entities.States;

/// <summary>
/// A queued revision whose issue has open blockers: an issue with open blockers starts no implement run. It holds
/// everything its <see cref="RevisionQueuedIssue"/> carried, so when the blockers close it unblocks only to that queued
/// revision, with the same trigger, feedback cutoff and attempt counters (as <see cref="TriageBlockedIssue"/> does for
/// triage, ADR 0102). Its pull request closing fails it as continuable.
/// It is not a <see cref="QueuedIssue"/>: it is never a dispatch candidate and holds no worker slot.
/// </summary>
public sealed class RevisionBlockedIssue : Issue
{
    public override IssueStage Stage => IssueStage.Implement;

    internal override IssueClosedReaction IssueClosedReaction => IssueClosedReaction.Rest.Instance;

    internal override PullRequestClosedReaction PullRequestClosedReaction => new PullRequestClosedReaction.Fail(Fail);

    public override bool NeedsAction => false;

    public override bool AwaitsDispatch => true;

    public override bool WaitsOnBlockers => true;

    public override string? TransitionCause => Trigger.Discriminator;

    public override TimeBucket TimeBucket => TimeBucket.Waiting;

    public override IssueLifecycleStep LifecycleStep => IssueLifecycleStep.Queued;

    public override RunKind? RunKind => RevisionRunKind.Of(Trigger);

    // Private parameterless constructor for EF Core materialization.
    private RevisionBlockedIssue()
    {
    }

    private RevisionBlockedIssue(IssueId id, DateTimeOffset enteredStateAt) : base(id, enteredStateAt)
    {
    }

    public string BranchName { get; private set; } = string.Empty;

    public string PullRequestUrl { get; private set; } = string.Empty;

    public override string? LinkedPullRequestUrl => NullIfEmpty(PullRequestUrl);

    // Placeholder replaced by the factory method or EF materialisation; invalid until assigned.
    public RevisionTrigger Trigger { get; private set; } = new RevisionTrigger.ReviewFeedback([], 0, null);

    /// <inheritdoc cref="RevisionQueuedIssue.PriorFeedbackCutoffAt"/>
    public DateTimeOffset? PriorFeedbackCutoffAt { get; private set; }

    public int RebaseConflictAttempts { get; private set; }

    /// <inheritdoc cref="QueuedIssue.ContinuedWithoutAnswer"/>
    public bool ContinuedWithoutAnswer { get; private set; }

    internal static RevisionBlockedIssue FromRevisionQueued(
        RevisionQueuedIssue source,
        IReadOnlyList<int> blockers,
        DateTimeOffset transitionedAt)
    {
        if (blockers.Count == 0)
        {
            throw new InvalidOperationException("Cannot block an issue without specifying at least one blocker.");
        }

        RevisionBlockedIssue blocked = new(source.Id, transitionedAt);
        blocked.CopySharedPropertiesFrom(source);
        blocked.SetBlockedBy(blockers);
        blocked.BranchName = source.BranchName;
        blocked.PullRequestUrl = source.PullRequestUrl;
        blocked.Trigger = source.Trigger;
        blocked.PriorFeedbackCutoffAt = source.PriorFeedbackCutoffAt;
        blocked.RebaseConflictAttempts = source.RebaseConflictAttempts;
        blocked.ContinuedWithoutAnswer = source.ContinuedWithoutAnswer;
        return blocked;
    }

    /// <summary>
    /// Triage released an issue that holds open work with a pull request while it has open blockers: the
    /// <see cref="RevisionTrigger.SpecChanged"/> revision on its branch and pull request waits for them, as
    /// <see cref="RevisionQueuedIssue.FromTriage"/> would queue it.
    /// </summary>
    internal static RevisionBlockedIssue FromTriage(
        Issue source,
        TriageVerdict.Ready? verdict,
        string branchName,
        string pullRequestUrl,
        DateTimeOffset transitionedAt)
    {
        if (source.BlockedBy.Count == 0)
        {
            throw new InvalidOperationException("Cannot block an issue without specifying at least one blocker.");
        }

        RevisionBlockedIssue blocked = new(source.Id, transitionedAt);
        blocked.CopySharedPropertiesFrom(source);
        blocked.SetBlockedBy(source.BlockedBy);
        if (verdict is not null)
        {
            blocked.RecordTriageVerdict(verdict);
        }

        blocked.ReleaseOpenWork();
        blocked.BranchName = branchName;
        blocked.PullRequestUrl = pullRequestUrl;
        blocked.Trigger = new RevisionTrigger.SpecChanged();
        blocked.StartRound();
        blocked.ResetReviewFixAttempts();
        blocked.ResetChecksFixAttempts();
        blocked.ResetBeforeReadyRounds();
        blocked.RebaseConflictAttempts = 0;
        return blocked;
    }

    public RevisionQueuedIssue Unblock(DateTimeOffset transitionedAt)
    {
        RevisionQueuedIssue queued = RevisionQueuedIssue.FromRevisionBlocked(this, transitionedAt);
        AddDomainEvent(new Events.IssueRevisionQueued(Id, MonitoredRepositoryId));
        return queued;
    }

    /// <summary>The pull request the held revision would revise was closed without merging.</summary>
    private ContinuableFailedIssue Fail(string failureReason, FailureCategory failureCategory, DateTimeOffset failedAt)
    {
        ContinuableFailedIssue failed = ContinuableFailedIssue.FromRevisionBlocked(
            this,
            failureReason,
            failureCategory,
            failedAt);
        AddDomainEvent(new Events.IssueContinuableFailed(Id, MonitoredRepositoryId));
        return failed;
    }

    /// <summary>
    /// The issue's spec was rewritten since its last triage (ADR 0125): it goes back to triage holding its branch and
    /// pull request, so a ready verdict resumes the work on them.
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
