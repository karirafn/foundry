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

[IntegrationEventHandlerIdentity("Issues.ChecksRetriedBeforeFix")]
internal sealed class ChecksRetriedBeforeFixHandler(
    DbContext db,
    IDomainEventDispatcher domainEventDispatcher,
    ILogger<ChecksRetriedBeforeFixHandler> logger) : IIntegrationEventHandler<ChecksRetriedBeforeFix>
{
    public async Task HandleAsync(ChecksRetriedBeforeFix @event, CancellationToken cancellationToken)
    {
        Issue? issue = await db.Set<Issue>()
            .Where(i => i.MonitoredRepositoryId == @event.RepositoryId)
            .FirstOrDefaultAsync(i => i.IssueNumber == @event.IssueNumber, cancellationToken);

        if (issue is not ChecksPendingIssue checksPending || !checksPending.CanRetryBeforeFixFor(@event.HeadSha))
        {
            logger.LogWarning(
                "ChecksRetriedBeforeFix received for repository {RepositoryId} issue {IssueNumber} but its checks rerun before a fix for that head is spent or it left the checks gate (state: {State}); ignoring.",
                @event.RepositoryId,
                @event.IssueNumber,
                issue?.GetType().Name ?? "not found");
            return;
        }

        ChecksPendingIssue retried = checksPending.RecordFixChecksRetried(@event.HeadSha, @event.RetriedAt);
        await db.TransitionAsync(checksPending, retried, TransitionOrigin.System, domainEventDispatcher, cancellationToken);
    }
}
