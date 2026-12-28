namespace Foundry.Modules.Issues.Contracts;

/// <summary>
/// A checks-pending issue as the checks gate reads it. <paramref name="OwedChecksRetryHeadSha"/> is the head commit
/// a red verdict retries the failing CI jobs on, or <see langword="null"/> when no retry is owed.
/// <paramref name="ChecksRetriedAt"/> is set while retried jobs have not been read pending yet.
/// <paramref name="InfrastructureChecksRetryHeadSha"/> is the head an infrastructure-failed verdict's jobs were already
/// retried on, or <see langword="null"/> when no infrastructure retry was spent. <paramref name="BranchName"/> is the
/// pull request's branch, which a Checks Run of its head is requested for.
/// </summary>
public sealed record ChecksPendingIssueInfo(
    int IssueNumber,
    string PullRequestUrl,
    DateTimeOffset EnteredChecksPendingAt,
    DateTimeOffset FeedbackCutoffAt,
    string BranchName,
    string? OwedChecksRetryHeadSha = null,
    DateTimeOffset? ChecksRetriedAt = null,
    string? InfrastructureChecksRetryHeadSha = null);
