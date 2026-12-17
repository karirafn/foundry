using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Workers.Contracts;

using FailureCategoryVO = Foundry.Modules.Workers.Contracts.FailureCategory;

namespace Foundry.Modules.Issues.Domain.Entities.States;

public sealed class RevisionFailedIssue : Issue, IAutoRetryableFailedState
{
    public override IssueStage Stage => IssueStage.Implement;

    internal override IssueClosedReaction IssueClosedReaction => IssueClosedReaction.Rest.Instance;

    internal override PullRequestClosedReaction PullRequestClosedReaction => PullRequestClosedReaction.Ignore.Instance;

    public override bool NeedsAction => true;

    public override bool AwaitsDispatch => false;

    public override bool WaitsOnBlockers => false;

    public override string? TransitionCause => FailureCategory.Value;

    public override TimeBucket TimeBucket => TimeBucket.You;

    public override IssueLifecycleStep LifecycleStep => IssueLifecycleStep.Implement;

    public override RunKind? RunKind => null;

    // Private parameterless constructor for EF Core materialization.
    private RevisionFailedIssue()
    {
    }

    private RevisionFailedIssue(IssueId id, DateTimeOffset enteredStateAt) : base(id, enteredStateAt)
    {
    }

    public WorkerRunId WorkerRunId { get; private set; }

    public string BranchName { get; private set; } = string.Empty;

    public string PullRequestUrl { get; private set; } = string.Empty;

    public override string? LinkedPullRequestUrl => NullIfEmpty(PullRequestUrl);

    // Placeholder replaced by the factory method or EF materialisation; invalid until assigned.
    public RevisionTrigger Trigger { get; private set; } = new RevisionTrigger.ReviewFeedback([], 0, null);

    /// <summary>
    /// The feedback cutoff of the state a revision that consumed no comments started from (issue #925);
    /// <see langword="null"/> when the revision consumed comments or predates the field.
    /// </summary>
    public DateTimeOffset? PriorFeedbackCutoffAt { get; private set; }

    public int RebaseConflictAttempts { get; private set; }

    public string FailureReason { get; private set; } = string.Empty;

    public FailureCategoryVO FailureCategory { get; private set; } = FailureCategoryVO.NonZeroExit;

    public DateTimeOffset FailedAt { get; private set; }

    internal static RevisionFailedIssue FromRevisionInProgress(
        RevisionInProgressIssue source,
        string failureReason,
        FailureCategoryVO failureCategory,
        DateTimeOffset failedAt)
    {
        RevisionFailedIssue failed = new(source.Id, failedAt);
        failed.CopySharedPropertiesFrom(source);
        failed.WorkerRunId = source.WorkerRunId;
        failed.BranchName = source.BranchName;
        failed.PullRequestUrl = source.PullRequestUrl;
        failed.Trigger = source.Trigger;
        failed.PriorFeedbackCutoffAt = source.PriorFeedbackCutoffAt;
        failed.RebaseConflictAttempts = source.RebaseConflictAttempts;
        failed.FailureReason = failureReason;
        failed.FailureCategory = failureCategory;
        failed.FailedAt = failedAt;
        return failed;
    }

    internal static RevisionFailedIssue FromPublishBlocked(
        PublishBlockedIssue source,
        RevisionTrigger trigger,
        string failureReason,
        FailureCategoryVO failureCategory,
        DateTimeOffset failedAt)
    {
        RevisionFailedIssue failed = new(source.Id, failedAt);
        failed.CopySharedPropertiesFrom(source);
        failed.WorkerRunId = source.WorkerRunId;
        failed.BranchName = source.BranchName;
        failed.PullRequestUrl = source.PullRequestUrl;
        failed.Trigger = trigger;
        failed.PriorFeedbackCutoffAt = source.PriorFeedbackCutoffAt;
        failed.RebaseConflictAttempts = source.RebaseConflictAttempts;
        failed.FailureReason = failureReason;
        failed.FailureCategory = failureCategory;
        failed.FailedAt = failedAt;
        return failed;
    }

    internal static RevisionFailedIssue FromPublishFailed(
        PublishFailedIssue source,
        RevisionTrigger trigger,
        string failureReason,
        FailureCategoryVO failureCategory,
        DateTimeOffset failedAt)
    {
        RevisionFailedIssue failed = new(source.Id, failedAt);
        failed.CopySharedPropertiesFrom(source);
        failed.WorkerRunId = source.WorkerRunId;
        failed.BranchName = source.BranchName;
        failed.PullRequestUrl = source.PullRequestUrl;
        failed.Trigger = trigger;
        failed.PriorFeedbackCutoffAt = source.PriorFeedbackCutoffAt;
        failed.RebaseConflictAttempts = source.RebaseConflictAttempts;
        failed.FailureReason = failureReason;
        failed.FailureCategory = failureCategory;
        failed.FailedAt = failedAt;
        return failed;
    }

    public RevisionQueuedIssue Retry(DateTimeOffset transitionedAt)
    {
        RevisionQueuedIssue revisionQueued = RevisionQueuedIssue.FromRevisionFailed(this, transitionedAt);
        AddDomainEvent(new Events.IssueRevisionQueued(Id, MonitoredRepositoryId));
        return revisionQueued;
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
