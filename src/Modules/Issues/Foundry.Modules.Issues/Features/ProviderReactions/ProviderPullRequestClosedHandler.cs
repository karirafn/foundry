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

[IntegrationEventHandlerIdentity("Issues.ProviderPullRequestClosed")]
internal sealed class ProviderPullRequestClosedHandler(
    DbContext db,
    IDomainEventDispatcher domainEventDispatcher,
    ILogger<ProviderPullRequestClosedHandler> logger) : IIntegrationEventHandler<ProviderPullRequestClosed>
{
    public async Task HandleAsync(ProviderPullRequestClosed @event, CancellationToken cancellationToken)
    {
        Issue? issue = await db.Set<Issue>()
            .Where(i => i.MonitoredRepositoryId == @event.RepositoryId)
            .FirstOrDefaultAsync(i => i.IssueNumber == @event.IssueNumber, cancellationToken);

        ContinuableFailedIssue? failed = issue?.ReactToProviderPullRequestClosed(DateTimeOffset.UtcNow);
        if (issue is null || failed is null)
        {
            logger.LogWarning(
                "ProviderPullRequestClosed received for repository {RepositoryId} issue {IssueNumber} but its state ignores a pull request closing (state: {State}); ignoring.",
                @event.RepositoryId,
                @event.IssueNumber,
                issue?.GetType().Name ?? "not found");
            return;
        }

        await db.TransitionAsync(issue, failed, TransitionOrigin.Person, domainEventDispatcher, cancellationToken);
    }
}
