using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Shared;

using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Issues.Features.StateChanges;

/// <summary>
/// Broadcasts <c>IssueUpdated</c> for each issue whose conflict wait changed without a state change, so the board and
/// an open issue pane show or clear <c>conflictWaitsFor</c> without a reload.
/// </summary>
[IntegrationEventHandlerIdentity("Issues.ReviewConflictQueueChangedBroadcast")]
internal sealed class ReviewConflictQueueChangedHandler(DbContext db, IssueStateChangedHandler stateChangedHandler)
    : IIntegrationEventHandler<ReviewConflictQueueChanged>
{
    public async Task HandleAsync(ReviewConflictQueueChanged @event, CancellationToken cancellationToken)
    {
        List<int> issueNumbers = [.. @event.IssueNumbers];
        List<IssueId> issueIds = await db.Set<Issue>()
            .AsNoTracking()
            .Where(i => i.MonitoredRepositoryId == @event.RepositoryId && issueNumbers.Contains(i.IssueNumber))
            .OrderBy(i => i.IssueNumber)
            .Select(i => i.Id)
            .ToListAsync(cancellationToken);

        foreach (IssueId issueId in issueIds)
        {
            await stateChangedHandler.BroadcastSummaryAsync(issueId, cancellationToken);
        }
    }
}
