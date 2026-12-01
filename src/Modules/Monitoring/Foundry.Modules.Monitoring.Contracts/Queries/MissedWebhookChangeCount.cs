namespace Foundry.Modules.Monitoring.Contracts.Queries;

public sealed record MissedWebhookChangeCount(MonitoredRepositoryId RepositoryId, MissedChangeCategory Category, int Count);
