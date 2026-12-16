using Foundry.Shared;

namespace Foundry.Modules.Monitoring.Contracts;

/// <summary>
/// A review issue's pull request conflicts with the default branch, judged by a check of
/// <paramref name="PullRequestHeadSha"/>. The Issues module ignores it when the pull request has moved since.
/// </summary>
public sealed record ReviewPullRequestConflicted(
    MonitoredRepositoryId RepositoryId,
    int IssueNumber,
    string PullRequestHeadSha) : IIntegrationEvent;
