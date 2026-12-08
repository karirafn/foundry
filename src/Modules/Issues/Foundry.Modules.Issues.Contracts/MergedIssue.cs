using Foundry.Modules.Monitoring.Contracts;

namespace Foundry.Modules.Issues.Contracts;

/// <summary>
/// An issue that completed with its pull request merged, in its repository (kept after the repository is removed) and
/// when it completed.
/// </summary>
public sealed record MergedIssue(IssueId IssueId, MonitoredRepositoryId MonitoredRepositoryId, DateTimeOffset CompletedAt);
