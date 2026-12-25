using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Features.StateChanges;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Shared;

using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Issues.Features.ProviderReactions;

/// <summary>
/// Records that Foundry marked the issue's pull request ready, and broadcasts <c>IssueUpdated</c> because the mark can
/// land without a state change (the review pass's backstop), so the dashboard stops calling it a draft.
/// </summary>
[IntegrationEventHandlerIdentity("Issues.PullRequestMarkedReady")]
internal sealed class PullRequestMarkedReadyHandler(DbContext db, IssueStateChangedHandler stateChangedHandler)
    : IIntegrationEventHandler<PullRequestMarkedReady>
{
    public async Task HandleAsync(PullRequestMarkedReady @event, CancellationToken cancellationToken)
    {
        Issue? issue = await db.Set<Issue>()
            .Where(i => i.MonitoredRepositoryId == @event.RepositoryId)
            .FirstOrDefaultAsync(i => i.IssueNumber == @event.IssueNumber, cancellationToken);

        if (issue is null || !issue.RecordPullRequestMarkedReady(@event.PullRequestUrl))
        {
            return;
        }

        await db.SaveChangesAsync(cancellationToken);
        await stateChangedHandler.BroadcastSummaryAsync(issue.Id, cancellationToken);
    }
}
