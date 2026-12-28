using Foundry.Shared;

namespace Foundry.Modules.Monitoring.Contracts;

/// <summary>
/// Foundry reran the failing CI jobs of a red verdict read on <paramref name="HeadSha"/> at
/// <paramref name="RetriedAt"/>, before starting a fix run. The issue waits on the rerun jobs' verdict.
/// </summary>
public sealed record ChecksRetriedBeforeFix(
    MonitoredRepositoryId RepositoryId,
    int IssueNumber,
    string HeadSha,
    DateTimeOffset RetriedAt) : IIntegrationEvent;
