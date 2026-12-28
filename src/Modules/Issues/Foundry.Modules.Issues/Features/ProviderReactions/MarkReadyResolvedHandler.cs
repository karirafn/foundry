using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Issues.Infrastructure;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Shared;
using Foundry.Shared.Infrastructure;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Issues.Features.ProviderReactions;

/// <summary>
/// Moves a mark-ready-pending issue on to review once Monitoring's mark-ready step resolved (ADR 0120), recording the
/// pull request as marked ready when it was. Any other state — including an issue that already left mark-ready-pending
/// on an earlier delivery or was closed meanwhile — is ignored, so redelivery is a no-op beyond inbox dedup.
/// </summary>
[IntegrationEventHandlerIdentity("Issues.MarkReadyResolved")]
internal sealed class MarkReadyResolvedHandler(
    DbContext db,
    IDomainEventDispatcher domainEventDispatcher,
    TimeProvider timeProvider,
    ILogger<MarkReadyResolvedHandler> logger) : IIntegrationEventHandler<MarkReadyResolved>
{
    public async Task HandleAsync(MarkReadyResolved @event, CancellationToken cancellationToken)
    {
        Issue? issue = await db.Set<Issue>()
            .Where(i => i.MonitoredRepositoryId == @event.RepositoryId)
            .FirstOrDefaultAsync(i => i.IssueNumber == @event.IssueNumber, cancellationToken);

        if (issue is not MarkReadyPendingIssue markReadyPendingIssue)
        {
            logger.LogWarning(
                "MarkReadyResolved received for repository {RepositoryId} issue {IssueNumber} but it is not a MarkReadyPendingIssue (state: {State}); ignoring.",
                @event.RepositoryId,
                @event.IssueNumber,
                issue?.GetType().Name ?? "not found");
            return;
        }

        Issue next = markReadyPendingIssue.ResolveMarkReady(@event.Marked, timeProvider.GetUtcNow());
        await db.TransitionAsync(markReadyPendingIssue, next, TransitionOrigin.System, domainEventDispatcher, cancellationToken);
    }
}
