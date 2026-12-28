using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.ValueObjects;

namespace Foundry.Testing;

/// <summary>
/// Routes an issue to review on a pull request Foundry already marked ready, so it skips <c>mark_ready_pending</c>
/// and enters <see cref="ReviewIssue"/> directly (ADR 0120). For tests whose subject is the review state, not the
/// mark-ready step.
/// </summary>
public static class MarkedReadyReview
{
    /// <summary>Records the issue's current pull request as marked ready, as Monitoring's mark-ready step does.</summary>
    public static TIssue MarkedReady<TIssue>(this TIssue issue)
        where TIssue : Issue
    {
        issue.RecordPullRequestMarkedReady(issue.LinkedPullRequestUrl
            ?? throw new InvalidOperationException("Only an issue holding a pull request can have it marked ready."));
        return issue;
    }

    public static ReviewIssue ToReviewMarkedReady(
        this ChecksPendingIssue checksPending,
        ChecksOutcome checksOutcome,
        string? verifiedHeadSha,
        DateTimeOffset transitionedAt)
    {
        checksPending.RecordPullRequestMarkedReady(checksPending.PullRequestUrl);
        return (ReviewIssue)checksPending.ToReview(checksOutcome, verifiedHeadSha, transitionedAt);
    }

    public static ReviewIssue ToReviewMarkedReady(
        this MergePendingIssue mergePending,
        MergeOutcome mergeOutcome,
        DateTimeOffset transitionedAt)
    {
        mergePending.RecordPullRequestMarkedReady(mergePending.PullRequestUrl);
        return (ReviewIssue)mergePending.ToReview(mergeOutcome, transitionedAt);
    }
}
