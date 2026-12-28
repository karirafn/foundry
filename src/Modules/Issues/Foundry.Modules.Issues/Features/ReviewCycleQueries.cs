using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Monitoring.Contracts;

using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Issues.Features;

internal sealed class ReviewCycleQueries(DbContext db) : IReviewCycleQueries
{
    public async Task<IReadOnlySet<int>> GetReviewCycleIssueNumbersAsync(
        MonitoredRepositoryId repositoryId,
        CancellationToken cancellationToken)
    {
        List<int> numbers = await db.Set<Issue>()
            .AsNoTracking()
            .Where(i => i.MonitoredRepositoryId == repositoryId)
            .Where(i => i is ReviewIssue
                || i is RevisionQueuedIssue
                || i is RevisionInProgressIssue
                || i is RebasePendingIssue
                || i is ChecksPendingIssue
                || i is ReviewQueuedIssue
                || i is ReviewInProgressIssue)
            .Select(i => i.IssueNumber)
            .ToListAsync(cancellationToken);

        return numbers.ToHashSet();
    }
}
