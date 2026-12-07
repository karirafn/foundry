using Foundry.Modules.Improvement.Contracts;
using Foundry.Modules.Improvement.Domain.Audits;

using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Improvement.Features.Retrospectives;

/// <summary>
/// Tells open dashboards that an audit moved to a new status. Every Improvement write that moves an audit broadcasts
/// through it, and only after the move is committed, so a dashboard never shows a status that was rolled back.
/// </summary>
internal sealed class AuditUpdates(DbContext dbContext, AuditSnapshots snapshots, IAuditBroadcaster broadcaster)
{
    /// <summary>Saves the tracked changes, then broadcasts <paramref name="audit"/>.</summary>
    public async Task SaveAsync(Audit audit, CancellationToken cancellationToken)
    {
        await dbContext.SaveChangesAsync(cancellationToken);
        await BroadcastAsync(audit, cancellationToken);
    }

    /// <summary>Broadcasts <paramref name="audit"/>; for a caller that committed the change itself.</summary>
    public async Task BroadcastAsync(Audit audit, CancellationToken cancellationToken) =>
        await broadcaster.BroadcastAsync(await snapshots.DescribeAsync(audit, cancellationToken), cancellationToken);
}
