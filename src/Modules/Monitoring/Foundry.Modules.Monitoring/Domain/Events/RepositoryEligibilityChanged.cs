using Foundry.Modules.Monitoring.Contracts;
using Foundry.Shared;

namespace Foundry.Modules.Monitoring.Domain.Events;

/// <summary>
/// The repository's stored eligibility moved to a different value; an unchanged re-evaluation raises nothing.
/// </summary>
internal sealed record RepositoryEligibilityChanged(MonitoredRepositoryId RepositoryId) : IDomainEvent;
