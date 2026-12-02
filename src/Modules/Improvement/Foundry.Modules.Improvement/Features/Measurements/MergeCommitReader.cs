using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Shared;

namespace Foundry.Modules.Improvement.Features.Measurements;

internal static class MergeCommitReader
{
    /// <summary>
    /// Reads, from the repository the issue was filed to, the commit a merged Foundry-targeted suggestion landed as, and
    /// records it. A failed read or a merge the provider names no commit for leaves it unread for a later attempt.
    /// </summary>
    public static async Task TryRecordAsync(
        Suggestion suggestion,
        ICommitAncestryQueries commitAncestryQueries,
        CancellationToken cancellationToken)
    {
        if (!suggestion.Target.IsFoundry
            || suggestion.MergeCommit is not null
            || suggestion.MergedPullRequestUrl is not { } pullRequestUrl
            || suggestion.FilingRepositoryId is not { } repositoryId)
        {
            return;
        }

        Result<MergeCommitLookup> lookup = await commitAncestryQueries.GetMergeCommitAsync(
            repositoryId,
            pullRequestUrl,
            cancellationToken);

        if (lookup is Result<MergeCommitLookup>.Success { Value: MergeCommitLookup.Landed landed })
        {
            suggestion.RecordMergeCommit(landed.Commit);
        }
    }
}
