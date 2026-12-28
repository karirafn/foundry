using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.ValueObjects;

namespace Foundry.Modules.Issues.Domain.Entities.States;

public sealed class CompletedIssue : Issue
{
    public override IssueStage Stage => IssueStage.Done;

    internal override IssueClosedReaction IssueClosedReaction => IssueClosedReaction.Preserve.Instance;

    internal override PullRequestClosedReaction PullRequestClosedReaction => PullRequestClosedReaction.Ignore.Instance;

    public override bool NeedsAction => false;

    public override bool AwaitsDispatch => false;

    public override bool WaitsOnBlockers => false;

    public override string? TransitionCause => null;

    public override TimeBucket TimeBucket => TimeBucket.FoundryCode;

    public override IssueLifecycleStep LifecycleStep => IssueLifecycleStep.Done;

    public override RunKind? RunKind => null;

    // Private parameterless constructor for EF Core materialization.
    private CompletedIssue()
    {
    }

    private CompletedIssue(IssueId id, DateTimeOffset enteredStateAt) : base(id, enteredStateAt)
    {
    }

    public string BranchName { get; private set; } = string.Empty;

    public string PullRequestUrl { get; private set; } = string.Empty;

    public override string? LinkedPullRequestUrl => NullIfEmpty(PullRequestUrl);

    public DateTimeOffset CompletedAt { get; private set; }

    /// <summary>
    /// Whether the issue's pull request had merged when it completed; <see langword="false"/> for an issue closed without
    /// a merge, and for rows stored before the fact was recorded.
    /// </summary>
    public bool PullRequestMerged { get; private set; }

    /// <summary>Records whether the pull request had merged when the issue completed, and returns this issue.</summary>
    internal CompletedIssue WithPullRequestMerged(bool merged)
    {
        PullRequestMerged = merged;
        return this;
    }

    internal static CompletedIssue FromReview(ReviewIssue source, DateTimeOffset completedAt)
    {
        CompletedIssue completed = new(source.Id, completedAt);
        completed.CopySharedPropertiesFrom(source);
        completed.BranchName = source.BranchName;
        completed.PullRequestUrl = source.PullRequestUrl;
        completed.CompletedAt = completedAt;
        return completed;
    }

    internal static CompletedIssue FromReviewStep<TSource>(TSource source, DateTimeOffset completedAt)
        where TSource : Issue, IReviewStepState
    {
        CompletedIssue completed = new(source.Id, completedAt);
        completed.CopySharedPropertiesFrom(source);
        completed.BranchName = source.BranchName;
        completed.PullRequestUrl = source.PullRequestUrl;
        completed.CompletedAt = completedAt;
        return completed;
    }

    internal static CompletedIssue FromRebasePending(RebasePendingIssue source, DateTimeOffset completedAt)
    {
        CompletedIssue completed = new(source.Id, completedAt);
        completed.CopySharedPropertiesFrom(source);
        completed.BranchName = source.BranchName;
        completed.PullRequestUrl = source.PullRequestUrl;
        completed.CompletedAt = completedAt;
        return completed;
    }

    internal static CompletedIssue FromChecksPending(ChecksPendingIssue source, DateTimeOffset completedAt)
    {
        CompletedIssue completed = new(source.Id, completedAt);
        completed.CopySharedPropertiesFrom(source);
        completed.BranchName = source.BranchName;
        completed.PullRequestUrl = source.PullRequestUrl;
        completed.CompletedAt = completedAt;
        return completed;
    }

    internal static CompletedIssue FromMergePending(MergePendingIssue source, DateTimeOffset completedAt)
    {
        CompletedIssue completed = new(source.Id, completedAt);
        completed.CopySharedPropertiesFrom(source);
        completed.BranchName = source.BranchName;
        completed.PullRequestUrl = source.PullRequestUrl;
        completed.CompletedAt = completedAt;
        return completed;
    }

    internal static CompletedIssue FromMarkReadyPending(MarkReadyPendingIssue source, DateTimeOffset completedAt)
    {
        CompletedIssue completed = new(source.Id, completedAt);
        completed.CopySharedPropertiesFrom(source);
        completed.BranchName = source.BranchName;
        completed.PullRequestUrl = source.PullRequestUrl;
        completed.CompletedAt = completedAt;
        return completed;
    }

    internal static CompletedIssue FromAwaitingInput(AwaitingInputIssue source, DateTimeOffset completedAt)
    {
        CompletedIssue completed = new(source.Id, completedAt);
        completed.CopySharedPropertiesFrom(source);
        (completed.BranchName, completed.PullRequestUrl) = source.ResumeTarget switch
        {
            ResumeTarget.Revision revision => (revision.BranchName, revision.PullRequestUrl),
            ResumeTarget.Continuation continuation => (continuation.BranchName, string.Empty),
            _ => (string.Empty, string.Empty),
        };
        completed.CompletedAt = completedAt;
        return completed;
    }

    internal static CompletedIssue FromPublishBlocked(PublishBlockedIssue source, DateTimeOffset completedAt)
    {
        CompletedIssue completed = new(source.Id, completedAt);
        completed.CopySharedPropertiesFrom(source);
        completed.BranchName = source.BranchName;
        completed.PullRequestUrl = source.PullRequestUrl;
        completed.CompletedAt = completedAt;
        return completed;
    }

    internal static CompletedIssue FromPublishFailed(PublishFailedIssue source, DateTimeOffset completedAt)
    {
        CompletedIssue completed = new(source.Id, completedAt);
        completed.CopySharedPropertiesFrom(source);
        completed.BranchName = source.BranchName;
        completed.PullRequestUrl = source.PullRequestUrl;
        completed.CompletedAt = completedAt;
        return completed;
    }

    internal static CompletedIssue FromInProgress(
        InProgressIssue source,
        string branchName,
        string pullRequestUrl,
        DateTimeOffset completedAt)
    {
        CompletedIssue completed = new(source.Id, completedAt);
        completed.CopySharedPropertiesFrom(source);
        completed.BranchName = branchName;
        completed.PullRequestUrl = pullRequestUrl;
        completed.CompletedAt = completedAt;
        return completed;
    }
}
