using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;

using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Monitoring.Features.ReviewConflict;

/// <summary>
/// Reads an issue's conflict wait from the repository's <see cref="ReviewConflictCheck"/> rows, forgetting the rows
/// of issues outside the review cycle as the check does, so a holder that already left frees the slot here too.
/// </summary>
internal sealed class ReviewConflictQueries(DbContext dbContext, IReviewCycleQueries reviewCycleQueries)
    : IReviewConflictQueries
{
    public async Task<int?> GetConflictWaitsForAsync(
        MonitoredRepositoryId repositoryId,
        int issueNumber,
        string? pullRequestHeadSha,
        CancellationToken cancellationToken)
    {
        List<ReviewConflictCheck> rows = await dbContext.Set<ReviewConflictCheck>()
            .AsNoTracking()
            .Where(c => c.MonitoredRepositoryId == repositoryId)
            .ToListAsync(cancellationToken);
        if (!rows.Any(c => c.IssueNumber == issueNumber && c.Outcome == ReviewConflictOutcome.Conflict))
        {
            return null;
        }

        ReviewConflictQueue queue = ReviewConflictQueue.From(repositoryId, rows);
        queue.Forget(await reviewCycleQueries.GetReviewCycleIssueNumbersAsync(repositoryId, cancellationToken));
        return queue.WaitsFor(issueNumber, pullRequestHeadSha);
    }

    public async Task<IReadOnlyDictionary<(MonitoredRepositoryId RepositoryId, int IssueNumber), int>> GetConflictWaitsAsync(
        IReadOnlyCollection<(MonitoredRepositoryId RepositoryId, int IssueNumber, string? PullRequestHeadSha)> issues,
        CancellationToken cancellationToken)
    {
        Dictionary<(MonitoredRepositoryId RepositoryId, int IssueNumber), int> waits = [];
        List<MonitoredRepositoryId> repositoryIds = issues.Select(i => i.RepositoryId).Distinct().ToList();
        if (repositoryIds.Count == 0)
        {
            return waits;
        }

        ILookup<MonitoredRepositoryId, ReviewConflictCheck> rowsByRepository = (await dbContext.Set<ReviewConflictCheck>()
                .AsNoTracking()
                .Where(c => repositoryIds.Contains(c.MonitoredRepositoryId))
                .ToListAsync(cancellationToken))
            .ToLookup(c => c.MonitoredRepositoryId);

        foreach (IGrouping<MonitoredRepositoryId, (MonitoredRepositoryId RepositoryId, int IssueNumber, string? PullRequestHeadSha)> repository
            in issues.GroupBy(i => i.RepositoryId))
        {
            List<ReviewConflictCheck> rows = rowsByRepository[repository.Key].ToList();
            HashSet<int> conflicting = rows
                .Where(c => c.Outcome == ReviewConflictOutcome.Conflict)
                .Select(c => c.IssueNumber)
                .ToHashSet();
            if (!repository.Any(i => conflicting.Contains(i.IssueNumber)))
            {
                continue;
            }

            ReviewConflictQueue queue = ReviewConflictQueue.From(repository.Key, rows);
            queue.Forget(await reviewCycleQueries.GetReviewCycleIssueNumbersAsync(repository.Key, cancellationToken));
            foreach ((MonitoredRepositoryId repositoryId, int issueNumber, string? head) in repository)
            {
                if (queue.WaitsFor(issueNumber, head) is int holder)
                {
                    waits[(repositoryId, issueNumber)] = holder;
                }
            }
        }

        return waits;
    }
}
