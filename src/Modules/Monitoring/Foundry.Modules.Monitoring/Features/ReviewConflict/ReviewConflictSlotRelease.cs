using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Contracts.Events;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Features.Webhooks.Nudges;
using Foundry.Shared;

using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Monitoring.Features.ReviewConflict;

/// <summary>
/// Nudges the review conflict check when the slot holder leaves the review cycle, so the check frees the slot and
/// moves on at once rather than on the next push or scheduled poll. It listens to every exit the Issues module announces
/// (finished, merge pending, awaiting input); the scheduled poll frees a slot whose holder left unannounced (a failed
/// review run, a transient failure retried automatically). Nudges never change state, so redelivery only adds a
/// coalesced nudge.
/// </summary>
internal sealed class ReviewConflictSlotRelease(DbContext dbContext, WebhookNudgeQueue nudgeQueue)
{
    public async Task NudgeIfHolderAsync(
        MonitoredRepositoryId repositoryId,
        int issueNumber,
        CancellationToken cancellationToken)
    {
        bool holdsSlot = await dbContext.Set<ReviewConflictCheck>()
            .AsNoTracking()
            .AnyAsync(
                c => c.MonitoredRepositoryId == repositoryId && c.IssueNumber == issueNumber && c.HoldsSlot,
                cancellationToken);
        if (holdsSlot)
        {
            nudgeQueue.TryEnqueue(new Nudge(new NudgeKey(repositoryId, NudgePass.ReviewConflict)));
        }
    }
}

/// <summary>A slot holder that merges or closes finishes: its slot frees.</summary>
[IntegrationEventHandlerIdentity("Monitoring.ReviewConflictSlotReleaseOnFinished")]
internal sealed class ReviewConflictIssueFinishedHandler(IIssueQueries issueQueries, ReviewConflictSlotRelease slotRelease)
    : IIntegrationEventHandler<IssueFinished>
{
    public async Task HandleAsync(IssueFinished @event, CancellationToken cancellationToken)
    {
        if (await issueQueries.GetIssueSummaryAsync(new IssueId(@event.IssueId), cancellationToken) is { } summary)
        {
            await slotRelease.NudgeIfHolderAsync(
                MonitoredRepositoryId.From(summary.RepositoryId),
                summary.IssueNumber,
                cancellationToken);
        }
    }
}

/// <summary>A slot holder whose pull request goes to Foundry's merge leaves the review cycle: its slot frees.</summary>
[IntegrationEventHandlerIdentity("Monitoring.ReviewConflictSlotReleaseOnMergePending")]
internal sealed class ReviewConflictIssueEnteredMergePendingHandler(ReviewConflictSlotRelease slotRelease)
    : IIntegrationEventHandler<IssueEnteredMergePending>
{
    public Task HandleAsync(IssueEnteredMergePending @event, CancellationToken cancellationToken) =>
        slotRelease.NudgeIfHolderAsync(@event.RepositoryId, @event.IssueNumber, cancellationToken);
}

/// <summary>A slot holder whose fix stops to ask a person questions leaves the review cycle: its slot frees.</summary>
[IntegrationEventHandlerIdentity("Monitoring.ReviewConflictSlotReleaseOnAwaitingInput")]
internal sealed class ReviewConflictIssueEnteredAwaitingInputHandler(ReviewConflictSlotRelease slotRelease)
    : IIntegrationEventHandler<IssueEnteredAwaitingInput>
{
    public Task HandleAsync(IssueEnteredAwaitingInput @event, CancellationToken cancellationToken) =>
        slotRelease.NudgeIfHolderAsync(@event.RepositoryId, @event.IssueNumber, cancellationToken);
}
