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

        DateTimeOffset now = DateTimeOffset.UtcNow;

        switch (issue)
        {
            case ReviewIssue reviewIssue:
            {
                CompletedIssue completed = reviewIssue.Complete(now).WithPullRequestMerged(@event.PullRequestMerged);
                await db.TransitionAsync(reviewIssue, completed, TransitionOrigin.Person, domainEventDispatcher, cancellationToken);
                break;
            }

            case ChecksPendingIssue checksPendingIssue:
            {
                CompletedIssue completed = checksPendingIssue.Complete(now).WithPullRequestMerged(@event.PullRequestMerged);
                await db.TransitionAsync(checksPendingIssue, completed, TransitionOrigin.Person, domainEventDispatcher, cancellationToken);
                break;
            }

            case RebasePendingIssue rebasePendingIssue:
            {
                CompletedIssue completed = rebasePendingIssue.Complete(now).WithPullRequestMerged(@event.PullRequestMerged);
                await db.TransitionAsync(rebasePendingIssue, completed, TransitionOrigin.Person, domainEventDispatcher, cancellationToken);
                break;
            }

            case MergePendingIssue mergePendingIssue:
            {
                CompletedIssue completed = mergePendingIssue.Complete(now).WithPullRequestMerged(@event.PullRequestMerged);
                await db.TransitionAsync(mergePendingIssue, completed, TransitionOrigin.Person, domainEventDispatcher, cancellationToken);
                break;
            }

            case AwaitingInputIssue awaitingInputIssue:
            {
                CompletedIssue completed = awaitingInputIssue.Complete(now).WithPullRequestMerged(@event.PullRequestMerged);
                await db.TransitionAsync(awaitingInputIssue, completed, TransitionOrigin.Person, domainEventDispatcher, cancellationToken);
                break;
            }

            case PublishBlockedIssue publishBlockedIssue:
            {
                CompletedIssue completed = publishBlockedIssue.Complete(now).WithPullRequestMerged(@event.PullRequestMerged);
                await db.TransitionAsync(publishBlockedIssue, completed, TransitionOrigin.Person, domainEventDispatcher, cancellationToken);
                break;
            }

            case ReviewQueuedIssue reviewQueuedIssue:
            {
                CompletedIssue completed = reviewQueuedIssue.Complete(now).WithPullRequestMerged(@event.PullRequestMerged);
                await db.TransitionAsync(reviewQueuedIssue, completed, TransitionOrigin.Person, domainEventDispatcher, cancellationToken);
                break;
            }

            case ReviewInProgressIssue reviewInProgressIssue:
            {
                CompletedIssue completed = reviewInProgressIssue.Complete(now).WithPullRequestMerged(@event.PullRequestMerged);
                await db.TransitionAsync(reviewInProgressIssue, completed, TransitionOrigin.Person, domainEventDispatcher, cancellationToken);
                break;
            }

            case ReviewFailedIssue reviewFailedIssue:
            {
                CompletedIssue completed = reviewFailedIssue.Complete(now).WithPullRequestMerged(@event.PullRequestMerged);
                await db.TransitionAsync(reviewFailedIssue, completed, TransitionOrigin.Person, domainEventDispatcher, cancellationToken);
                break;
            }

            case PublishFailedIssue publishFailedIssue:
            {
                CompletedIssue completed = publishFailedIssue.Complete(now).WithPullRequestMerged(@event.PullRequestMerged);
                await db.TransitionAsync(publishFailedIssue, completed, TransitionOrigin.Person, domainEventDispatcher, cancellationToken);
                break;
            }

            default:
                logger.LogWarning(
                    "ProviderIssueClosed received for repository {RepositoryId} issue {IssueNumber} but it is not in review, a review step, checks pending, rebase pending, merge pending, awaiting input, publish blocked or publish failed (state: {State}); ignoring.",
                    @event.RepositoryId,
                    @event.IssueNumber,
                    issue?.GetType().Name ?? "not found");
                break;
        }
    }
}
