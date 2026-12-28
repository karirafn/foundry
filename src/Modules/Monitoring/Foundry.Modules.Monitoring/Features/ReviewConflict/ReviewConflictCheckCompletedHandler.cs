using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Features.Webhooks.Nudges;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Events;
using Foundry.Shared;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Monitoring.Features.ReviewConflict;

/// <summary>
/// Records the result of a review conflict check (a <see cref="BranchRebaseCompleted"/> with a
/// <see cref="BranchRebaseCompleted.CheckKey"/>): a conflict that takes the slot sends the issue to its conflict fix
/// with <see cref="ReviewPullRequestConflicted"/> and ends this round of checks; any other recorded result nudges the
/// check on to the next pull request. A result that is not clean, up to date or a conflict leaves the row unchanged,
/// so the pair is checked again on the next nudge or poll; so does a result for a pair the issue no longer has.
/// </summary>
[IntegrationEventHandlerIdentity("Monitoring.ReviewConflictCheckCompleted")]
internal sealed class ReviewConflictCheckCompletedHandler(
    DbContext dbContext,
    IIssuePollQueries issuePollQueries,
    ReviewConflictQueueStore store,
    IIntegrationEventDispatcher integrationEventDispatcher,
    WebhookNudgeQueue nudgeQueue,
    TimeProvider timeProvider,
    ILogger<ReviewConflictCheckCompletedHandler> logger)
    : IIntegrationEventHandler<BranchRebaseCompleted>
{
    public async Task HandleAsync(BranchRebaseCompleted @event, CancellationToken cancellationToken)
    {
        if (@event.CheckKey is not { } checkKey)
        {
            return;
        }

        if (ReviewConflictPair.FromCheckKey(checkKey) is not { } pair)
        {
            logger.LogWarning(
                "Ignored a conflict check of issue #{IssueNumber} in repository {RepositoryId}: its check key {CheckKey} names no pair.",
                @event.IssueNumber,
                @event.RepositoryId.Value,
                checkKey);
            return;
        }

        if (ToOutcome(@event.Outcome) is not { } outcome)
        {
            logger.LogInformation(
                "Conflict check of issue #{IssueNumber} in repository {RepositoryId} ended {Outcome}; the pair is checked again on the next push or poll.",
                @event.IssueNumber,
                @event.RepositoryId.Value,
                @event.Outcome);
            return;
        }

        MonitoredRepository? repository = await dbContext.Set<MonitoredRepository>()
            .FirstOrDefaultAsync(r => r.Id == @event.RepositoryId, cancellationToken);
        IReadOnlyList<ReviewIssueInfo> reviewIssues = await issuePollQueries.GetReviewIssuesAsync(
            @event.RepositoryId,
            cancellationToken);
        ReviewIssueInfo? issue = reviewIssues.FirstOrDefault(i => i.IssueNumber == @event.IssueNumber);

        if (repository is not { RebaseAfterRun: true }
            || issue is null
            || !string.Equals(issue.VerifiedHeadSha, pair.PullRequestHeadSha, StringComparison.Ordinal))
        {
            logger.LogInformation(
                "Ignored a conflict check of issue #{IssueNumber} in repository {RepositoryId}: the check is off, or the issue left review or moved since.",
                @event.IssueNumber,
                @event.RepositoryId.Value);
            return;
        }

        RecordedCheck recorded = await RecordAsync(@event.RepositoryId, reviewIssues, issue, pair, outcome, cancellationToken);

        logger.LogInformation(
            "Conflict check of issue #{IssueNumber} in repository {RepositoryId} found {Outcome}{SlotNote}.",
            issue.IssueNumber,
            @event.RepositoryId.Value,
            outcome,
            recorded.TookSlot ? "; it holds the conflict-fix slot" : string.Empty);

        if (!recorded.TookSlot)
        {
            nudgeQueue.TryEnqueue(new Nudge(new NudgeKey(@event.RepositoryId, NudgePass.ReviewConflict)));
        }
    }

    // A check that took the slot since this handler loaded the queue makes the save lose; loaded again, the slot reads
    // held and the conflict waits. Losing twice leaves the event to the relay's retry.
    private async Task<RecordedCheck> RecordAsync(
        MonitoredRepositoryId repositoryId,
        IReadOnlyList<ReviewIssueInfo> reviewIssues,
        ReviewIssueInfo issue,
        ReviewConflictPair pair,
        ReviewConflictOutcome outcome,
        CancellationToken cancellationToken)
    {
        const int maxAttempts = 2;
        for (int attempt = 1; ; attempt++)
        {
            LoadedReviewConflictQueue loaded = await store.LoadAsync(repositoryId, cancellationToken);
            RecordedCheck recorded = loaded.Queue.Record(reviewIssues, issue, pair, outcome, timeProvider.GetUtcNow());
            if (recorded.IsNew)
            {
                store.Add(recorded.Row);
            }

            if (recorded.TookSlot)
            {
                await integrationEventDispatcher.DispatchAsync(
                    [new ReviewPullRequestConflicted(repositoryId, issue.IssueNumber, pair.PullRequestHeadSha)],
                    cancellationToken);
            }

            if (await store.SaveAsync(loaded, cancellationToken) is ReviewConflictSave.Saved)
            {
                return recorded;
            }

            if (attempt == maxAttempts)
            {
                throw new InvalidOperationException(
                    $"Conflict check of issue #{issue.IssueNumber} in repository {repositoryId.Value} lost {maxAttempts} saves to concurrent checks.");
            }
        }
    }

    private static ReviewConflictOutcome? ToOutcome(BranchRebaseOutcome outcome) =>
        outcome switch
        {
            BranchRebaseOutcome.Clean => ReviewConflictOutcome.Clean,
            BranchRebaseOutcome.UpToDate => ReviewConflictOutcome.UpToDate,
            BranchRebaseOutcome.Conflict => ReviewConflictOutcome.Conflict,
            _ => null,
        };
}
