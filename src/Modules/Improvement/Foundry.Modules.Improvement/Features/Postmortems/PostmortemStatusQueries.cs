using Foundry.Modules.Improvement.Contracts.Queries;
using Foundry.Modules.Improvement.Domain.Postmortems;

using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Improvement.Features.Postmortems;

/// <summary>Reads the latest postmortem record of each asked issue in one query.</summary>
internal sealed class PostmortemStatusQueries(DbContext dbContext) : IPostmortemStatusQueries
{
    public async Task<IReadOnlyDictionary<Guid, PostmortemStatusInfo>> GetLatestPostmortemStatusesAsync(
        IReadOnlyCollection<Guid> issueIds,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(issueIds);

        if (issueIds.Count == 0)
        {
            return new Dictionary<Guid, PostmortemStatusInfo>();
        }

        List<Guid> ids = [.. issueIds.Distinct()];

        // finished_at is stored as fixed-width ISO 8601 UTC text, so the text comparison orders it in time.
        List<Postmortem> latest = await dbContext.Set<Postmortem>()
            .AsNoTracking()
            .Where(p => ids.Contains(p.IssueId))
            .Where(p => !dbContext.Set<Postmortem>().Any(later => later.IssueId == p.IssueId && later.FinishedAt > p.FinishedAt))
            .ToListAsync(cancellationToken);

        // Two records share a finish time only when a backfilled record and a live one name the same terminal entry;
        // the live record, which names its entry, is the one that moves.
        return latest
            .GroupBy(p => p.IssueId)
            .ToDictionary(
                group => group.Key,
                group => ToInfo(group.OrderBy(p => p.TransitionId is null).First()));
    }

    private static PostmortemStatusInfo ToInfo(Postmortem postmortem) =>
        new(
            PostmortemStatusTokenTable.Table.ToToken(postmortem.Status),
            postmortem.SkippedReason is { } reason ? PostmortemSkippedReasonTokenTable.Table.ToToken(reason) : null,
            postmortem.FailureCategory,
            postmortem.FinishedAt);
}
