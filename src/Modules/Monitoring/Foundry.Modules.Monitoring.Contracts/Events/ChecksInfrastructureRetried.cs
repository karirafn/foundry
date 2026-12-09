using Foundry.Shared;

namespace Foundry.Modules.Monitoring.Contracts;

/// <summary>
/// Foundry retried every failing CI job of a red verdict read on <paramref name="HeadSha"/> whose failing checks were
/// all infrastructure failures, at <paramref name="RetriedAt"/>. The issue waits on the retried jobs' verdict.
/// </summary>
public sealed record ChecksInfrastructureRetried(
    MonitoredRepositoryId RepositoryId,
    int IssueNumber,
    string HeadSha,
    DateTimeOffset RetriedAt) : IIntegrationEvent;
