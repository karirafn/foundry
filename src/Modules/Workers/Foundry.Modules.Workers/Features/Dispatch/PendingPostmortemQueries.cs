using Foundry.Modules.Settings.Contracts.Queries;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Modules.Workers.Domain.Entities;

using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Workers.Features.Dispatch;

internal sealed class PendingPostmortemQueries(
    DbContext dbContext,
    IGlobalSettingsQueries settingsQueries) : IPendingPostmortemQueries
{
    public async Task<IReadOnlyList<WaitingPostmortem>> GetWaitingPostmortemsAsync(CancellationToken cancellationToken)
    {
        if (!await settingsQueries.GetSelfImprovementEnabledAsync(cancellationToken))
        {
            return [];
        }

        List<PendingPostmortem> pending = await dbContext.Set<PendingPostmortem>()
            .AsNoTracking()
            .ToListAsync(cancellationToken);

        return [.. pending.Select(p => new WaitingPostmortem(p.IssueId.Value, p.RequestedAt))];
    }
}
