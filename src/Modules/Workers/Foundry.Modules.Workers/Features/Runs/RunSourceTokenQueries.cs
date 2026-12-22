using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;

using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Workers.Features.Runs;

internal sealed class RunSourceTokenQueries(DbContext db) : IRunSourceTokenQueries
{
    public async Task<Guid?> FindLiveRunRepositoryAsync(RunSourceTokenHash tokenHash, CancellationToken cancellationToken)
    {
        RunSourceTokenHash? hash = tokenHash;

        // An active run names its repository; a starting run names the one the Publisher prepared its base from.
        MonitoredRepositoryId? activeRepository = await db.Set<ActiveRun>()
            .AsNoTracking()
            .Where(r => r.SourceTokenHash == hash)
            .Select(r => (MonitoredRepositoryId?)r.MonitoredRepositoryId)
            .FirstOrDefaultAsync(cancellationToken);

        if (activeRepository is { } active)
        {
            return active.Value;
        }

        MonitoredRepositoryId? startingRepository = await db.Set<StartingRun>()
            .AsNoTracking()
            .Where(r => r.SourceTokenHash == hash)
            .Select(r => r.PreparedRepositoryId)
            .FirstOrDefaultAsync(cancellationToken);

        if (startingRepository is { } starting)
        {
            return starting.Value;
        }

        // A Checks Run holds a token only while it runs (ADR 0146).
        MonitoredRepositoryId? checksRepository = await db.Set<ChecksRun>()
            .AsNoTracking()
            .Where(r => r.SourceTokenHash == hash && r.Status == ChecksRunStatus.Running)
            .Select(r => (MonitoredRepositoryId?)r.RepositoryId)
            .FirstOrDefaultAsync(cancellationToken);

        return checksRepository?.Value;
    }
}
