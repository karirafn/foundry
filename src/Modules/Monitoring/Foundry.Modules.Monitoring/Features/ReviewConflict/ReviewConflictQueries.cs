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
}
