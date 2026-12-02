using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Modules.Workers.Domain.Entities;

using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Workers.Features.Runs;

internal sealed class RunCommitQueries(DbContext db) : IRunCommitQueries
{
    public async Task<IReadOnlyList<RunFoundryCommit>> GetRunsCreatedBetweenAsync(
        DateTimeOffset after,
        DateTimeOffset before,
        CancellationToken cancellationToken)
    {
        // SQLite cannot compare DateTimeOffset columns, so the window is applied to the projected rows.
        List<RunFoundryCommit> runs = await db.Set<WorkerRun>()
            .AsNoTracking()
            .Select(r => new RunFoundryCommit(r.Id.Value, r.CreatedAt, r.FoundryCommit))
            .ToListAsync(cancellationToken);

        return [.. runs.Where(r => r.CreatedAt > after && r.CreatedAt < before).OrderBy(r => r.CreatedAt)];
    }
}
