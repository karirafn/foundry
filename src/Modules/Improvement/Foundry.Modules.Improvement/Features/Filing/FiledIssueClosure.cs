using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Improvement.Features.Measurements;
using Foundry.Modules.Improvement.Features.Suggestions;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;

using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Improvement.Features.Filing;

internal static class FiledIssueClosure
{
    /// <summary>Moves the suggestion whose filed issue is <paramref name="issueNumber"/> on the repository to closed-unmerged.</summary>
    public static async Task CloseUnmergedAsync(
        DbContext dbContext,
        SuggestionUpdates updates,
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
            await updates.SaveAsync(cancellationToken);
        }
    }

    /// <summary>
    /// Moves the suggestion whose filed issue is <paramref name="issueNumber"/> on the repository to merged, and reads the
    /// commit a Foundry-targeted change landed as; a failed read leaves it for the measurement to read again.
    /// </summary>
    public static async Task MarkMergedAsync(
        DbContext dbContext,
        SuggestionUpdates updates,
        ICommitAncestryQueries commitAncestryQueries,
        MonitoredRepositoryId repositoryId,
        int issueNumber,
        string? pullRequestUrl,
        DateTimeOffset mergedAt,
        CancellationToken cancellationToken)
    {
        List<Suggestion> filed = await dbContext.Set<Suggestion>()
            .Where(s => s.FilingRepositoryId == repositoryId && s.FiledIssueNumber == issueNumber)
            .ToListAsync(cancellationToken);

        List<Suggestion> merged = [.. filed.Where(s => s.State == SuggestionState.IssueCreated && s.MarkMerged(mergedAt, pullRequestUrl))];

        foreach (Suggestion suggestion in merged)
        {
            await MergeCommitReader.TryRecordAsync(suggestion, commitAncestryQueries, cancellationToken);
        }

        if (merged.Count > 0)
        {
            await updates.SaveAsync(cancellationToken);
        }
    }
}
