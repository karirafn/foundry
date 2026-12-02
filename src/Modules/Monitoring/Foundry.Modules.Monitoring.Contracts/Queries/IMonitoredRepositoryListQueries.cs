namespace Foundry.Modules.Monitoring.Contracts.Queries;

public interface IMonitoredRepositoryListQueries
{
    /// <summary>Every monitored repository that has not been removed, with its slug, in dispatch-position order.</summary>
    Task<IReadOnlyList<MonitoredRepositoryListing>> GetMonitoredRepositoriesAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Every repository ever monitored, removed ones included (ADR 0117), with its slug: text written while a repository
    /// was monitored may still name it after its removal.
    /// </summary>
    Task<IReadOnlyList<MonitoredRepositoryListing>> GetRepositoriesIncludingRemovedAsync(CancellationToken cancellationToken);
}

/// <summary>One monitored repository as listed: its id and its <c>owner/name</c> slug.</summary>
public sealed record MonitoredRepositoryListing(MonitoredRepositoryId Id, string Slug);
