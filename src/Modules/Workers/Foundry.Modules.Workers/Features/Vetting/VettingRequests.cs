using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;

using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Workers.Features.Vetting;

/// <summary>
/// Ends the <see cref="PendingVetting"/> a vetting run served, so a later request for the same suggestion and round is
/// stored afresh. The removal is only tracked: it commits with the save that publishes the run's verdict or failure.
/// </summary>
internal static class VettingRequests
{
    public static async Task RemoveForRunAsync(DbContext dbContext, WorkerRunId workerRunId, CancellationToken cancellationToken)
    {
        List<PendingVetting> served = await dbContext.Set<PendingVetting>()
            .Where(pending => pending.WorkerRunId == workerRunId)
            .ToListAsync(cancellationToken);

        dbContext.Set<PendingVetting>().RemoveRange(served);
    }
}
