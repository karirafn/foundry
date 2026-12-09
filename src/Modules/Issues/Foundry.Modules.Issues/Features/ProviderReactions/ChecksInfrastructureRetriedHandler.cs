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

[IntegrationEventHandlerIdentity("Issues.ChecksInfrastructureRetried")]
internal sealed class ChecksInfrastructureRetriedHandler(
    DbContext db,
    IDomainEventDispatcher domainEventDispatcher,
    ILogger<ChecksInfrastructureRetriedHandler> logger) : IIntegrationEventHandler<ChecksInfrastructureRetried>
{
    public async Task HandleAsync(ChecksInfrastructureRetried @event, CancellationToken cancellationToken)
    {
        Issue? issue = await db.Set<Issue>()
            .Where(i => i.MonitoredRepositoryId == @event.RepositoryId)
            .FirstOrDefaultAsync(i => i.IssueNumber == @event.IssueNumber, cancellationToken);

        if (issue is not ChecksPendingIssue checksPending || !checksPending.CanRetryInfrastructureFor(@event.HeadSha))
        {
            logger.LogWarning(
                "ChecksInfrastructureRetried received for repository {RepositoryId} issue {IssueNumber} but its infrastructure checks retry for that head is spent or it left the checks gate (state: {State}); ignoring.",
                @event.RepositoryId,
                @event.IssueNumber,
                issue?.GetType().Name ?? "not found");
            return;
        }

        ChecksPendingIssue retried = checksPending.RecordInfrastructureChecksRetried(@event.HeadSha, @event.RetriedAt);
        await db.TransitionAsync(checksPending, retried, TransitionOrigin.System, domainEventDispatcher, cancellationToken);
    }
}
