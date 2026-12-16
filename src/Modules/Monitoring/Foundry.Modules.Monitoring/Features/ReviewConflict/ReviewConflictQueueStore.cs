using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Shared;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Monitoring.Features.ReviewConflict;

/// <summary>
/// Loads a repository's <see cref="ReviewConflictQueue"/> with the rows of issues that left the review cycle already
/// dropped, and saves it, announcing every issue whose slot or wait changed with <see cref="ReviewConflictQueueChanged"/>.
/// </summary>
internal sealed class ReviewConflictQueueStore(
    DbContext dbContext,
    IReviewCycleQueries reviewCycleQueries,
    IIntegrationEventProcessor integrationEventProcessor,
    ILogger<ReviewConflictQueueStore> logger)
{
    public async Task<LoadedReviewConflictQueue> LoadAsync(
        MonitoredRepositoryId repositoryId,
        CancellationToken cancellationToken)
    {
        List<ReviewConflictCheck> rows = await dbContext.Set<ReviewConflictCheck>()
            .Where(c => c.MonitoredRepositoryId == repositoryId)
            .ToListAsync(cancellationToken);
        ReviewConflictQueue queue = ReviewConflictQueue.From(repositoryId, rows);
        IReadOnlyDictionary<int, ConflictWait> before = queue.Waits();

        IReadOnlySet<int> reviewCycle = await reviewCycleQueries.GetReviewCycleIssueNumbersAsync(
            repositoryId,
            cancellationToken);
        IReadOnlyList<ReviewConflictCheck> forgotten = queue.Forget(reviewCycle);
        dbContext.Set<ReviewConflictCheck>().RemoveRange(forgotten);

        if (forgotten.FirstOrDefault(r => r.HoldsSlot) is { } formerHolder)
        {
            logger.LogInformation(
                "Issue #{IssueNumber} left review in repository {RepositoryId}: its conflict-fix slot is free.",
                formerHolder.IssueNumber,
                repositoryId.Value);
        }

        return new LoadedReviewConflictQueue(queue, before);
    }

    public void Add(ReviewConflictCheck row) => dbContext.Set<ReviewConflictCheck>().Add(row);

    /// <summary>Saves the queue's rows, then announces the issues whose slot or wait now reads differently.</summary>
    public async Task SaveAsync(LoadedReviewConflictQueue loaded, CancellationToken cancellationToken)
    {
        await dbContext.SaveChangesAsync(cancellationToken);

        IReadOnlyDictionary<int, ConflictWait> after = loaded.Queue.Waits();
        List<int> changed = loaded.WaitsBefore.Keys.Union(after.Keys)
            .Where(n => !Equals(loaded.WaitsBefore.GetValueOrDefault(n), after.GetValueOrDefault(n)))
            .Order()
            .ToList();
        if (changed.Count == 0)
        {
            return;
        }

        ReviewConflictQueueChanged @event = new(loaded.Queue.RepositoryId, changed);
        try
        {
            // Delivered directly, not through the outbox: it only refreshes the board, and the rows are saved already.
            await integrationEventProcessor.ProcessAsync(Guid.NewGuid(), @event, cancellationToken);
        }
#pragma warning disable CA1031 // A failed refresh must not fail the check; the next change refreshes the board.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            logger.LogWarning(
                ex,
                "Failed to deliver {EventType} for repository {RepositoryId} directly.",
                nameof(ReviewConflictQueueChanged),
                @event.RepositoryId.Value);
        }
    }
}

/// <summary>A loaded queue and what its rows showed on the board before this pass changed them.</summary>
internal sealed record LoadedReviewConflictQueue(
    ReviewConflictQueue Queue,
    IReadOnlyDictionary<int, ConflictWait> WaitsBefore);
