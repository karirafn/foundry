using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Modules.Monitoring.Domain.Entities;

using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Monitoring.Features.Repositories;

internal sealed class MonitoredRepositoryListQueries(DbContext db) : IMonitoredRepositoryListQueries
{
    public async Task<IReadOnlyList<MonitoredRepositoryListing>> GetMonitoredRepositoriesAsync(CancellationToken cancellationToken)
    {
        List<MonitoredRepository> repositories = await db.Set<MonitoredRepository>()
            .AsNoTracking()
            .OrderBy(r => r.Position)
            .ToListAsync(cancellationToken);

        return [.. repositories.Select(r => new MonitoredRepositoryListing(r.Id, r.Slug.ToString()))];
    }
}
