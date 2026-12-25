using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Workers.Contracts;

using FailureCategoryVO = Foundry.Modules.Workers.Contracts.FailureCategory;

namespace Foundry.Modules.Issues.Domain.Entities.States;

/// <summary>
/// The Diff gate found possible secrets in the run's commits, so nothing was pushed (#788). The run is not terminal: its
/// unpublished work waits in its Hand-off volume until an operator discards the run or the volume's time to live does.
/// An operator can also confirm the findings as false positives (#899), which publishes the run with exactly those
/// findings suppressed. Retry Issue is not offered until the run is discarded.
/// </summary>
public sealed class PublishBlockedIssue : Issue
{
    public override IssueStage Stage => IssueStage.Implement;

    internal override IssueClosedReaction IssueClosedReaction => new IssueClosedReaction.Complete(Complete);

    internal override PullRequestClosedReaction PullRequestClosedReaction => PullRequestClosedReaction.Ignore.Instance;

    public override bool NeedsAction => true;

    public override bool AwaitsDispatch => false;

    public override bool WaitsOnBlockers => false;

    public override string? TransitionCause => Trigger?.Discriminator;

    public override TimeBucket TimeBucket => TimeBucket.You;

    public override IssueLifecycleStep LifecycleStep => IssueLifecycleStep.Publish;

    public override RunKind? RunKind => null;

    // Private parameterless constructor for EF Core materialization.
    private PublishBlockedIssue()
    {
    }

    private PublishBlockedIssue(IssueId id, DateTimeOffset enteredStateAt) : base(id, enteredStateAt)
    {
    }

    public WorkerRunId WorkerRunId { get; private set; }

    public string BranchName { get; private set; } = string.Empty;

    /// <summary>The revised pull request; empty for an implement run.</summary>
    public string PullRequestUrl { get; private set; } = string.Empty;

    public override string? LinkedPullRequestUrl => NullIfEmpty(PullRequestUrl);

    /// <summary>The revision's trigger, or <see langword="null"/> when the run was an implement run.</summary>
    public RevisionTrigger? Trigger { get; private set; }

    /// <summary>
    /// The feedback cutoff of the state a revision that consumed no comments started from (issue #925);
    /// <see langword="null"/> when the revision consumed comments or predates the field.
    /// </summary>
    public DateTimeOffset? PriorFeedbackCutoffAt { get; private set; }

    public int RebaseConflictAttempts { get; private set; }

    /// <summary>
    /// Whether the implement run was fresh or a continuation (#1060), so it resumes as the same run kind;
    /// <see langword="null"/> when the run was a revision.
    /// </summary>
    public ImplementRunOrigin? Origin { get; private set; }

    public bool IsRevision => Trigger is not null;

    public DateTimeOffset BlockedAt { get; private set; }

    internal static PublishBlockedIssue FromInProgress(InProgressIssue source, string branchName, DateTimeOffset blockedAt)
    {
        PublishBlockedIssue blocked = new(source.Id, blockedAt);
        blocked.CopySharedPropertiesFrom(source);
        blocked.WorkerRunId = source.WorkerRunId;
        blocked.BranchName = branchName;
        blocked.Origin = source.Origin;
        blocked.BlockedAt = blockedAt;
        return blocked;
    }

    internal static PublishBlockedIssue FromRevisionInProgress(RevisionInProgressIssue source, DateTimeOffset blockedAt)
    {
        PublishBlockedIssue blocked = new(source.Id, blockedAt);
        blocked.CopySharedPropertiesFrom(source);
        blocked.WorkerRunId = source.WorkerRunId;
        blocked.BranchName = source.BranchName;
        blocked.PullRequestUrl = source.PullRequestUrl;
        blocked.Trigger = source.Trigger;
        blocked.PriorFeedbackCutoffAt = source.PriorFeedbackCutoffAt;
        blocked.RebaseConflictAttempts = source.RebaseConflictAttempts;
        blocked.BlockedAt = blockedAt;
        return blocked;
    }

    /// <summary>
    /// An operator confirmed the run's findings as false positives (#899): the same run publishes again, so the issue
    /// returns to the work-in-progress state it left.
    /// </summary>
    public Issue ConfirmFalsePositives(DateTimeOffset transitionedAt)
    {
        if (Trigger is { } trigger)
        {
            RevisionInProgressIssue revision = RevisionInProgressIssue.FromPublishBlocked(this, trigger, transitionedAt);
            AddDomainEvent(new Events.IssueRevisionInProgress(Id, MonitoredRepositoryId));
            return revision;
        }

        InProgressIssue inProgress = InProgressIssue.FromPublishBlocked(this, ImplementOrigin(), transitionedAt);
        AddDomainEvent(new Events.IssueInProgress(Id, MonitoredRepositoryId));
        return inProgress;
    }

    /// <summary>
    /// The provider issue closed, so the run's unpublished work will never be published: the issue completes and the
    /// run is discarded.
    /// </summary>
    private CompletedIssue Complete(DateTimeOffset completedAt)
    {
        CompletedIssue completed = CompletedIssue.FromPublishBlocked(this, completedAt);
        AddDomainEvent(new Events.IssueCompleted(Id, MonitoredRepositoryId));
        AddDomainEvent(new Events.IssueClosedWithUnpublishedRun(Id, MonitoredRepositoryId, WorkerRunId));
        return completed;
    }

    /// <summary>
    /// The run ended without publishing: an operator discarded it, or its time to live did. Retry Issue then starts a
    /// new run from whatever the branch holds.
    /// </summary>
    public Issue Fail(string failureReason, FailureCategoryVO failureCategory, DateTimeOffset failedAt)
    {
        if (Trigger is { } trigger)
        {
            RevisionFailedIssue revisionFailed = RevisionFailedIssue.FromPublishBlocked(
                this,
                trigger,
                failureReason,
                failureCategory,
                failedAt);
            AddDomainEvent(new Events.IssueRevisionFailed(Id, MonitoredRepositoryId));
            return revisionFailed;
        }

        ContinuableFailedIssue failed = ContinuableFailedIssue.FromPublishBlocked(this, failureReason, failureCategory, failedAt);
        AddDomainEvent(new Events.IssueContinuableFailed(Id, MonitoredRepositoryId));
        return failed;
    }

    private ImplementRunOrigin ImplementOrigin() =>
        Origin ?? throw new InvalidOperationException($"Issue {Id} holds an implement run without its origin.");
}
