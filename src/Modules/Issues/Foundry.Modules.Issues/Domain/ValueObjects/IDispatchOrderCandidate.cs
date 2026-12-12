using Foundry.Modules.Monitoring.Contracts;

namespace Foundry.Modules.Issues.Domain.ValueObjects;

/// <summary>
/// A candidate for a free Worker Slot, walked by <see cref="CapacityAwareDispatchOrder"/>: a queued issue or a
/// <see cref="WaitingPostmortemCandidate"/>. Its repository's headroom decides whether it can be placed.
/// </summary>
internal interface IDispatchOrderCandidate
{
    MonitoredRepositoryId MonitoredRepositoryId { get; }
}
