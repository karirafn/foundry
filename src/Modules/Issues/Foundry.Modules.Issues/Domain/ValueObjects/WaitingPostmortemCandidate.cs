using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Monitoring.Contracts;

namespace Foundry.Modules.Issues.Domain.ValueObjects;

/// <summary>
/// A post-mortem waiting in the Workers module for a free Worker Slot, for <paramref name="FinishedIssue"/>. It counts
/// against its issue's repository headroom like a queued issue (ADR 0141).
/// </summary>
internal sealed record WaitingPostmortemCandidate(Issue FinishedIssue, DateTimeOffset RequestedAt) : IDispatchOrderCandidate
{
    public MonitoredRepositoryId MonitoredRepositoryId => FinishedIssue.MonitoredRepositoryId;

    public DispatchOrderKey KeyAt(int position) => DispatchOrderKey.ForPostmortem(FinishedIssue, RequestedAt, position);
}
