using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Workers.Contracts;

using FailureCategoryVO = Foundry.Modules.Workers.Contracts.FailureCategory;

namespace Foundry.Modules.Issues.Domain.Entities.States;

public sealed class ContinuableFailedIssue : Issue, IAutoRetryableFailedState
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
    private ContinuableFailedIssue()
    {
    }

    private ContinuableFailedIssue(IssueId id, DateTimeOffset enteredStateAt) : base(id, enteredStateAt)
    {
    }

    /// <summary>
    /// The run whose work failed; <see langword="null"/> when no run had started, as for a queued or held revision whose
    /// pull request closed.
    /// </summary>
    public WorkerRunId? WorkerRunId { get; private set; }

    public string BranchName { get; private set; } = string.Empty;

    public string PullRequestUrl { get; private set; } = string.Empty;

    public override string? LinkedPullRequestUrl => NullIfEmpty(PullRequestUrl);

    public string FailureReason { get; private set; } = string.Empty;

    public FailureCategoryVO FailureCategory { get; private set; } = FailureCategoryVO.NonZeroExit;

    public DateTimeOffset FailedAt { get; private set; }

    internal static ContinuableFailedIssue FromInProgress(
        InProgressIssue source,
        string branchName,
        string failureReason,
        FailureCategoryVO failureCategory,
        DateTimeOffset failedAt)
    {
        ContinuableFailedIssue failed = new(source.Id, failedAt);
        failed.CopySharedPropertiesFrom(source);
        failed.WorkerRunId = source.WorkerRunId;
        failed.BranchName = branchName;
        failed.FailureReason = failureReason;
        failed.FailureCategory = failureCategory;
        failed.FailedAt = failedAt;
        return failed;
    }

    internal static ContinuableFailedIssue FromAwaitingInput(
        AwaitingInputIssue source,
        ResumeTarget.Revision target,
        string failureReason,
        FailureCategoryVO failureCategory,
        DateTimeOffset failedAt)
    {
        ContinuableFailedIssue failed = new(source.Id, failedAt);
        failed.CopySharedPropertiesFrom(source);
        failed.WorkerRunId = source.WorkerRunId;
        failed.BranchName = target.BranchName;
        failed.PullRequestUrl = target.PullRequestUrl;
        failed.FailureReason = failureReason;
        failed.FailureCategory = failureCategory;
        failed.FailedAt = failedAt;
        return failed;
    }

    internal static ContinuableFailedIssue FromRebasePending(
        RebasePendingIssue source,
        string failureReason,
        FailureCategoryVO failureCategory,
        DateTimeOffset failedAt)
    {
        ContinuableFailedIssue failed = new(source.Id, failedAt);
        failed.CopySharedPropertiesFrom(source);
        failed.WorkerRunId = source.WorkerRunId;
        failed.BranchName = source.BranchName;
        failed.PullRequestUrl = source.PullRequestUrl;
        failed.FailureReason = failureReason;
        failed.FailureCategory = failureCategory;
        failed.FailedAt = failedAt;
        return failed;
    }

    internal static ContinuableFailedIssue FromChecksPending(
        ChecksPendingIssue source,
        string failureReason,
        FailureCategoryVO failureCategory,
        DateTimeOffset failedAt)
    {
        ContinuableFailedIssue failed = new(source.Id, failedAt);
        failed.CopySharedPropertiesFrom(source);
        failed.WorkerRunId = source.WorkerRunId;
        failed.BranchName = source.BranchName;
        failed.PullRequestUrl = source.PullRequestUrl;
        failed.FailureReason = failureReason;
        failed.FailureCategory = failureCategory;
        failed.FailedAt = failedAt;
        return failed;
    }

    internal static ContinuableFailedIssue FromMergePending(
        MergePendingIssue source,
        string failureReason,
        FailureCategoryVO failureCategory,
        DateTimeOffset failedAt)
    {
        ContinuableFailedIssue failed = new(source.Id, failedAt);
        failed.CopySharedPropertiesFrom(source);
        failed.WorkerRunId = source.WorkerRunId;
        failed.BranchName = source.BranchName;
        failed.PullRequestUrl = source.PullRequestUrl;
        failed.FailureReason = failureReason;
        failed.FailureCategory = failureCategory;
        failed.FailedAt = failedAt;
        return failed;
    }

    internal static ContinuableFailedIssue FromMarkReadyPending(
        MarkReadyPendingIssue source,
        string failureReason,
        FailureCategoryVO failureCategory,
        DateTimeOffset failedAt)
    {
        ContinuableFailedIssue failed = new(source.Id, failedAt);
        failed.CopySharedPropertiesFrom(source);
        failed.WorkerRunId = source.WorkerRunId;
        failed.BranchName = source.BranchName;
        failed.PullRequestUrl = source.PullRequestUrl;
        failed.FailureReason = failureReason;
        failed.FailureCategory = failureCategory;
        failed.FailedAt = failedAt;
        return failed;
    }

    internal static ContinuableFailedIssue FromReview(
        ReviewIssue source,
        string failureReason,
        FailureCategoryVO failureCategory,
        DateTimeOffset failedAt)
    {
        ContinuableFailedIssue failed = new(source.Id, failedAt);
        failed.CopySharedPropertiesFrom(source);
        failed.WorkerRunId = source.WorkerRunId;
        failed.BranchName = source.BranchName;
        failed.PullRequestUrl = source.PullRequestUrl;
        failed.FailureReason = failureReason;
        failed.FailureCategory = failureCategory;
        failed.FailedAt = failedAt;
        return failed;
    }

    internal static ContinuableFailedIssue FromReviewStep<TSource>(
        TSource source,
        string failureReason,
        FailureCategoryVO failureCategory,
        DateTimeOffset failedAt)
        where TSource : Issue, IReviewStepState
    {
        ContinuableFailedIssue failed = new(source.Id, failedAt);
        failed.CopySharedPropertiesFrom(source);
        failed.WorkerRunId = source.WorkerRunId;
        failed.BranchName = source.BranchName;
        failed.PullRequestUrl = source.PullRequestUrl;
        failed.FailureReason = failureReason;
        failed.FailureCategory = failureCategory;
        failed.FailedAt = failedAt;
        return failed;
    }

    internal static ContinuableFailedIssue FromPublishBlocked(
        PublishBlockedIssue source,
        string failureReason,
        FailureCategoryVO failureCategory,
        DateTimeOffset failedAt)
    {
        ContinuableFailedIssue failed = new(source.Id, failedAt);
        failed.CopySharedPropertiesFrom(source);
        failed.WorkerRunId = source.WorkerRunId;
        failed.BranchName = source.BranchName;
        failed.PullRequestUrl = source.PullRequestUrl;
        failed.FailureReason = failureReason;
        failed.FailureCategory = failureCategory;
        failed.FailedAt = failedAt;
        return failed;
    }

    internal static ContinuableFailedIssue FromPublishFailed(
        PublishFailedIssue source,
        string failureReason,
        FailureCategoryVO failureCategory,
        DateTimeOffset failedAt)
    {
        ContinuableFailedIssue failed = new(source.Id, failedAt);
        failed.CopySharedPropertiesFrom(source);
        failed.WorkerRunId = source.WorkerRunId;
        failed.BranchName = source.BranchName;
        failed.PullRequestUrl = source.PullRequestUrl;
        failed.FailureReason = failureReason;
        failed.FailureCategory = failureCategory;
        failed.FailedAt = failedAt;
        return failed;
    }

    internal static ContinuableFailedIssue FromRevisionQueued(
        RevisionQueuedIssue source,
        string failureReason,
        FailureCategoryVO failureCategory,
        DateTimeOffset failedAt) =>
        BeforeAnyRun(source, source.BranchName, source.PullRequestUrl, failureReason, failureCategory, failedAt);

    internal static ContinuableFailedIssue FromRevisionBlocked(
        RevisionBlockedIssue source,
        string failureReason,
        FailureCategoryVO failureCategory,
        DateTimeOffset failedAt) =>
        BeforeAnyRun(source, source.BranchName, source.PullRequestUrl, failureReason, failureCategory, failedAt);

    private static ContinuableFailedIssue BeforeAnyRun(
        Issue source,
        string branchName,
        string pullRequestUrl,
        string failureReason,
        FailureCategoryVO failureCategory,
        DateTimeOffset failedAt)
    {
        ContinuableFailedIssue failed = new(source.Id, failedAt);
        failed.CopySharedPropertiesFrom(source);
        failed.BranchName = branchName;
        failed.PullRequestUrl = pullRequestUrl;
        failed.FailureReason = failureReason;
        failed.FailureCategory = failureCategory;
        failed.FailedAt = failedAt;
        return failed;
    }

    public ContinuationQueuedIssue Retry(DateTimeOffset transitionedAt)
    {
        ContinuationQueuedIssue queued = ContinuationQueuedIssue.FromContinuableFailed(this, transitionedAt);
        AddDomainEvent(new Events.IssueContinuationQueued(Id, MonitoredRepositoryId));
        return queued;
    }

    /// <summary>
    /// Requeues the issue fresh, discarding the work on <see cref="BranchName"/>. The caller
    /// deletes the branch on the provider first so the next dispatch re-creates it from the
    /// default branch rather than continuing from the previous commits.
    /// </summary>
    public FreshQueuedIssue RetryFresh(DateTimeOffset transitionedAt)
    {
        FreshQueuedIssue queued = FreshQueuedIssue.FromRetry(this, transitionedAt);
        AddDomainEvent(new Events.IssueQueued(Id, MonitoredRepositoryId));
        return queued;
    }
}
