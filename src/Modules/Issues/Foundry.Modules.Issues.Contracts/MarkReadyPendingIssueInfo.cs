namespace Foundry.Modules.Issues.Contracts;

/// <param name="EnteredStateAt">
/// When the issue entered <c>mark_ready_pending</c>: the identity of this stay, so a later stay of the same issue is a
/// new episode.
/// </param>
/// <param name="IsPullRequestMarkedReady">True when Foundry already recorded the pull request as marked ready.</param>
public sealed record MarkReadyPendingIssueInfo(
    int IssueNumber,
    string PullRequestUrl,
    DateTimeOffset EnteredStateAt,
    bool IsPullRequestMarkedReady);
