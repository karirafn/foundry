using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Contracts;

using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Improvement.Features.Filing;

internal static class FiledIssueClosure
{
    /// <summary>Moves the suggestion whose filed issue is <paramref name="issueNumber"/> on the repository to closed-unmerged.</summary>
    public static async Task CloseUnmergedAsync(
        DbContext dbContext,
        MonitoredRepositoryId repositoryId,
        int issueNumber,
        DateTimeOffset closedAt,
        CancellationToken cancellationToken)
    {
        List<Suggestion> filed = await dbContext.Set<Suggestion>()
            .Where(s => s.FilingRepositoryId == repositoryId && s.FiledIssueNumber == issueNumber)
            .ToListAsync(cancellationToken);

        bool closed = false;

        foreach (Suggestion suggestion in filed.Where(s => s.State == SuggestionState.IssueCreated))
        {
            closed |= suggestion.CloseUnmerged(closedAt);
        }

        if (closed)
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
    }
}
