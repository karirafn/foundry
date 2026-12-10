namespace Foundry.Modules.Monitoring.Contracts;

/// <summary>
/// Tells connected dashboards that a repository's eligibility changed. Carries no eligibility: a client
/// re-reads the committed state, so broadcasts arriving out of order never leave a stale value behind.
/// </summary>
public interface IRepositoryEligibilityBroadcaster
{
    Task RepositoryEligibilityChangedAsync(MonitoredRepositoryId repositoryId, CancellationToken cancellationToken);
}
