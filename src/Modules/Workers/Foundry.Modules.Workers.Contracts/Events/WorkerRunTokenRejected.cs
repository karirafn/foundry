using Foundry.Shared;

namespace Foundry.Modules.Workers.Contracts;

/// <summary>
/// The provider rejected the account token (HTTP 401) when a run's publish used it. Monitoring confirms the rejection
/// with a token check of the repository's covering account, which marks the account Invalid when the check also fails.
/// </summary>
public sealed record WorkerRunTokenRejected(WorkerRunId WorkerRunId, Guid MonitoredRepositoryId) : IIntegrationEvent;
