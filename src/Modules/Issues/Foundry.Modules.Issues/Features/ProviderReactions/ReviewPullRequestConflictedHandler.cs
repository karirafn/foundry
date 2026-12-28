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

// Every ignore is logged at Information: a person's comment arriving first, a push after the check and outbox
// redelivery all leave the issue out of reach of this event in normal operation.
[IntegrationEventHandlerIdentity("Issues.ReviewPullRequestConflicted")]
internal sealed class ReviewPullRequestConflictedHandler(
    DbContext db,
    IDomainEventDispatcher domainEventDispatcher,
    TimeProvider timeProvider,
    ILogger<ReviewPullRequestConflictedHandler> logger) : IIntegrationEventHandler<ReviewPullRequestConflicted>
{
    public async Task HandleAsync(ReviewPullRequestConflicted @event, CancellationToken cancellationToken)
    {
        Issue? issue = await db.Set<Issue>()
            .Where(i => i.MonitoredRepositoryId == @event.RepositoryId)
            .FirstOrDefaultAsync(i => i.IssueNumber == @event.IssueNumber, cancellationToken);

        if (issue is not ReviewIssue reviewIssue)
        {
            logger.LogInformation(
                "ReviewPullRequestConflicted received for repository {RepositoryId} issue {IssueNumber} but it is not a ReviewIssue (state: {State}); ignoring.",
                @event.RepositoryId,
                @event.IssueNumber,
                issue?.GetType().Name ?? "not found");
            return;
        }

        RevisionQueuedIssue? queued = reviewIssue.ReviseForConflict(@event.PullRequestHeadSha, timeProvider.GetUtcNow());
        if (queued is null)
        {
            logger.LogInformation(
                "ReviewPullRequestConflicted received for repository {RepositoryId} issue {IssueNumber} but no conflict fix applies: the checked head {CheckedHeadSha} is not the Verified Head {VerifiedHeadSha}, or the conflict attempts {RebaseConflictAttempts} reached the cap {MaxRebaseConflictAttempts}; ignoring.",
                @event.RepositoryId,
                @event.IssueNumber,
                @event.PullRequestHeadSha,
                reviewIssue.VerifiedHeadSha ?? "unknown",
                reviewIssue.RebaseConflictAttempts,
                RebasePendingIssue.MaxRebaseConflictAttempts);
            return;
        }

        await db.TransitionAsync(reviewIssue, queued, TransitionOrigin.System, domainEventDispatcher, cancellationToken);
    }
}
