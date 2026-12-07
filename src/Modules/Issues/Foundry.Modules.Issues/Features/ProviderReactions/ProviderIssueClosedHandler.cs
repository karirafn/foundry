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

[IntegrationEventHandlerIdentity("Issues.ProviderIssueClosed")]
internal sealed class ProviderIssueClosedHandler(
    DbContext db,
    IDomainEventDispatcher domainEventDispatcher,
    ILogger<ProviderIssueClosedHandler> logger) : IIntegrationEventHandler<ProviderIssueClosed>
{
    public async Task HandleAsync(ProviderIssueClosed @event, CancellationToken cancellationToken)
    {
        Issue? issue = await db.Set<Issue>()
            .Where(i => i.MonitoredRepositoryId == @event.RepositoryId)
            .FirstOrDefaultAsync(i => i.IssueNumber == @event.IssueNumber, cancellationToken);

        CompletedIssue? completed = issue?.ReactToProviderIssueClosed(@event.PullRequestMerged, DateTimeOffset.UtcNow);
        if (issue is null || completed is null)
        {
            logger.LogWarning(
                "ProviderIssueClosed received for repository {RepositoryId} issue {IssueNumber} but its state does not complete on closure (state: {State}); ignoring.",
                @event.RepositoryId,
                @event.IssueNumber,
                issue?.GetType().Name ?? "not found");
            return;
        }

        await db.TransitionAsync(issue, completed, TransitionOrigin.Person, domainEventDispatcher, cancellationToken);
    }
}
