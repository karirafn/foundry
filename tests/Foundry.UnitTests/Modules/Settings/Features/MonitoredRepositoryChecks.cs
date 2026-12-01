using Foundry.Modules.Monitoring.Features.Repositories;
using Foundry.Modules.Settings.Features;

using Microsoft.EntityFrameworkCore;

namespace Foundry.UnitTests.Modules.Settings.Features;

/// <summary>Builds the Settings module's monitored-repository check over the real Monitoring queries on one database.</summary>
internal static class MonitoredRepositoryChecks
{
    internal static MonitoredRepositoryCheck Over(DbContext dbContext) =>
        new(new RepositorySlugQueries(dbContext), new RepositoryRemovalQueries(dbContext));
}
