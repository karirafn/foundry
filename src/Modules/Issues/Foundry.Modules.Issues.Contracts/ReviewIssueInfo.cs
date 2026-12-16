namespace Foundry.Modules.Issues.Contracts;

/// <summary>
/// A review issue as the review pass reads it. <paramref name="VerifiedHeadSha"/> is the head commit its checks
/// verdict was read against, or null when it is unknown (the pass then re-checks the issue).
/// <paramref name="IsPullRequestMarkedReady"/> is whether Foundry already marked this pull request ready for review.
/// <paramref name="ChecksPassed"/> is whether the stored checks verdict is passed; any other verdict has its checks
/// read again on an unchanged head, because a rerun of the same commits may since have turned green (ADR 0108).
/// <paramref name="BranchName"/> is the pull request's branch and <paramref name="EnteredReviewAt"/> when the issue entered
/// review; the review conflict check orders its checks by it. <paramref name="RebaseConflictAttempts"/> counts the
/// conflict-fix revisions spent since the branch last synced, out of <paramref name="RebaseConflictAttemptLimit"/>; the
/// Issues module ignores a conflict once the limit is reached.
/// </summary>
public sealed record ReviewIssueInfo(
    int IssueNumber,
    string PullRequestUrl,
    DateTimeOffset FeedbackCutoffAt,
    string? VerifiedHeadSha,
    bool ChecksPassed,
    bool IsPullRequestMarkedReady,
    string BranchName,
    DateTimeOffset EnteredReviewAt,
    int RebaseConflictAttempts,
    int RebaseConflictAttemptLimit);
