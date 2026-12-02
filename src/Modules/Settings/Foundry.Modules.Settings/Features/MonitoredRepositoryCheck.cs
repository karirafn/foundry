using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;

namespace Foundry.Modules.Settings.Features;

/// <summary>Answers whether a repository id names a repository Foundry still monitors, through the Monitoring Contracts.</summary>
internal sealed class MonitoredRepositoryCheck(
    IRepositorySlugQueries slugQueries,
    IRepositoryRemovalQueries removalQueries)
{
    public async Task<bool> IsMonitoredAsync(Guid repositoryId, CancellationToken cancellationToken)
    {
        MonitoredRepositoryId id = MonitoredRepositoryId.From(repositoryId);

        // The slug lookup also answers removed repositories (History keeps their slugs), so it proves the row exists
        // and the removal query rules out a removed one.
        IReadOnlyDictionary<MonitoredRepositoryId, RepositoryDisplayInfo> known =
            await slugQueries.GetRepositoryDisplayInfoAsync(new HashSet<MonitoredRepositoryId> { id }, cancellationToken);

        return known.ContainsKey(id) && !await removalQueries.IsRemovedAsync(id, cancellationToken);
    }
}
