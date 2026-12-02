using Foundry.Modules.Improvement.Contracts;
using Foundry.Modules.Improvement.Domain.Entities;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace Foundry.Modules.Improvement.Features.Suggestions;

/// <summary>
/// Saves the tracked changes and then tells open dashboards about every suggestion the save changed, so the Suggestions
/// tab updates without a reload. Every Improvement write that changes a suggestion saves through it.
/// </summary>
internal sealed class SuggestionUpdates(
    DbContext dbContext,
    SuggestionSummaries summaries,
    ISuggestionBroadcaster broadcaster)
{
    public async Task SaveAsync(CancellationToken cancellationToken)
    {
        dbContext.ChangeTracker.DetectChanges();
        List<Suggestion> changed = [.. dbContext.ChangeTracker.Entries<Suggestion>().Where(HasChanges).Select(e => e.Entity)];

        await dbContext.SaveChangesAsync(cancellationToken);

        foreach (SuggestionSummary summary in await summaries.DescribeAsync(changed, cancellationToken))
        {
            await broadcaster.BroadcastAsync(summary, cancellationToken);
        }
    }

    // A new sighting or state change is an added owned row; the suggestion's own row may stay unchanged.
    private static bool HasChanges(EntityEntry<Suggestion> entry) =>
        entry.State is not EntityState.Unchanged
        || entry.Navigations
            .OfType<CollectionEntry>()
            .Any(collection => collection.CurrentValue is { } items
                && items.Cast<object>().Any(item => collection.FindEntry(item)?.State is not (null or EntityState.Unchanged)));
}
