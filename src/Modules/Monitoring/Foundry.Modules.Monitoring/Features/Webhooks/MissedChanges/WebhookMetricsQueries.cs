using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Features.Polling;

using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Monitoring.Features.Webhooks.MissedChanges;

internal sealed class WebhookMetricsQueries(DbContext db) : IWebhookMetricsQueries
{
    private static readonly (PollChanges Flag, MissedChangeCategory Category)[] Categories =
    [
        (PollChanges.IssueListing, MissedChangeCategory.IssueListing),
        (PollChanges.Review, MissedChangeCategory.Review),
        (PollChanges.Checks, MissedChangeCategory.Checks),
        (PollChanges.BranchRules, MissedChangeCategory.BranchRules),
    ];

    public async Task<IReadOnlyList<MissedWebhookChangeCount>> GetMissedWebhookChangesAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken)
    {
        if (to <= from)
        {
            throw new ArgumentException($"The window must end after it starts; it runs from {from:O} to {to:O}.", nameof(to));
        }

        List<CategoriesCount> combinations = await db.Set<MissedWebhookChange>()
            .AsNoTracking()
            .Where(c => c.DetectedAt >= from && c.DetectedAt < to)
            .GroupBy(c => new { c.MonitoredRepositoryId, c.Categories })
            .Select(g => new CategoriesCount(g.Key.MonitoredRepositoryId, g.Key.Categories, g.Count()))
            .ToListAsync(cancellationToken);

        return
        [
            .. combinations
                .SelectMany(c => Categories
                    .Where(category => c.Categories.HasFlag(category.Flag))
                    .Select(category => (c.MonitoredRepositoryId, category.Category, c.Count)))
                .GroupBy(entry => (entry.MonitoredRepositoryId, entry.Category))
                .Select(g => new MissedWebhookChangeCount(g.Key.MonitoredRepositoryId, g.Key.Category, g.Sum(entry => entry.Count)))
                .OrderBy(count => count.RepositoryId.Value)
                .ThenBy(count => count.Category),
        ];
    }

    private sealed record CategoriesCount(MonitoredRepositoryId MonitoredRepositoryId, PollChanges Categories, int Count);
}
