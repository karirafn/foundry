using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Shared;
using Foundry.Shared.Infrastructure.Outbox;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Monitoring.Features.ReviewConflict;

/// <summary>
/// Loads a repository's <see cref="ReviewConflictQueue"/> with the rows of issues that left the review cycle already
/// dropped, and saves it, announcing every issue whose slot or wait changed with <see cref="ReviewConflictQueueChanged"/>.
/// A save that loses the slot to a check saved since the load is discarded, so the caller loads again and finds the
/// slot held.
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

    /// <summary>
    /// Saves the queue's rows, then announces the issues whose slot or wait now reads differently. Returns
    /// <see cref="ReviewConflictSave.LostRace"/>, with nothing saved or announced, when another scope saved a row of the
    /// repository since the load (it took the slot first, recorded the same issue first, or dropped a row first).
    /// </summary>
    public async Task<ReviewConflictSave> SaveAsync(LoadedReviewConflictQueue loaded, CancellationToken cancellationToken)
    {
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (IsReviewConflictCheckConflict(ex))
        {
            DiscardUnsaved();
            logger.LogInformation(
                "A concurrent review conflict check of repository {RepositoryId} saved first; this one is discarded.",
                loaded.Queue.RepositoryId.Value);
            return ReviewConflictSave.LostRace;
        }

        IReadOnlyDictionary<int, ConflictWait> after = loaded.Queue.Waits();
        List<int> changed = loaded.WaitsBefore.Keys.Union(after.Keys)
            .Where(n => !Equals(loaded.WaitsBefore.GetValueOrDefault(n), after.GetValueOrDefault(n)))
            .Order()
            .ToList();
        if (changed.Count == 0)
        {
            return ReviewConflictSave.Saved;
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

        return ReviewConflictSave.Saved;
    }

    // The module does not reference the SQLite provider, so a unique violation is read from its message, which names
    // the table's columns ("UNIQUE constraint failed: review_conflict_checks.monitored_repository_id"). A row another
    // scope already updated or removed surfaces as a concurrency exception naming that row.
    private static bool IsReviewConflictCheckConflict(DbUpdateException ex) =>
        ex is DbUpdateConcurrencyException
            ? ex.Entries.Count > 0 && ex.Entries.All(e => e.Entity is ReviewConflictCheck)
            : ex.InnerException?.Message is { } message
                && message.Contains(
                    $"UNIQUE constraint failed: {ReviewConflictCheckConfiguration.TableName}.",
                    StringComparison.OrdinalIgnoreCase);

    // The scope's context outlives this save (a poll runs every pass of every repository in one scope), so the rows and
    // the outbox messages the failed save harvested are detached rather than left for the next pass's save to commit.
    private void DiscardUnsaved()
    {
        foreach (EntityEntry entry in dbContext.ChangeTracker.Entries().ToList())
        {
            if (entry.Entity is ReviewConflictCheck || entry is { Entity: OutboxMessage, State: EntityState.Added })
            {
                entry.State = EntityState.Detached;
            }
        }
    }
}

/// <summary>What <see cref="ReviewConflictQueueStore.SaveAsync"/> did with the queue.</summary>
internal enum ReviewConflictSave
{
    Saved,

    /// <summary>Another scope saved a row of the repository first; nothing was saved.</summary>
    LostRace,
}

/// <summary>A loaded queue and what its rows showed on the board before this pass changed them.</summary>
internal sealed record LoadedReviewConflictQueue(
    ReviewConflictQueue Queue,
    IReadOnlyDictionary<int, ConflictWait> WaitsBefore);
