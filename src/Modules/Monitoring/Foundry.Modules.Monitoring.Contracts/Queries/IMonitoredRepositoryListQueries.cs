namespace Foundry.Modules.Monitoring.Contracts.Queries;

public interface IMonitoredRepositoryListQueries
{
    /// <summary>Every monitored repository that has not been removed, with its slug, in dispatch-position order.</summary>
    Task<IReadOnlyList<MonitoredRepositoryListing>> GetMonitoredRepositoriesAsync(CancellationToken cancellationToken);
}

/// <summary>One monitored repository as listed: its id and its <c>owner/name</c> slug.</summary>
public sealed record MonitoredRepositoryListing(MonitoredRepositoryId Id, string Slug);
