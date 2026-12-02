using Foundry.Shared;

namespace Foundry.Modules.Monitoring.Contracts.Queries;

/// <summary>Reads where a merged change landed, and whether a later commit contains it, from a repository's provider.</summary>
public interface ICommitAncestryQueries
{
    /// <summary>
    /// The commit the merged pull/merge request at <paramref name="pullRequestUrl"/> landed as on its target branch;
    /// <see langword="null"/> when it has not merged or the provider names no valid commit.
    /// </summary>
    Task<Result<MergeCommitLookup>> GetMergeCommitAsync(
        MonitoredRepositoryId repositoryId,
        string pullRequestUrl,
        CancellationToken cancellationToken);

    /// <summary>
    /// Whether <paramref name="ancestor"/> is an ancestor of, or equal to, <paramref name="descendant"/>. A provider
    /// failure is a failure, never <see langword="false"/>.
    /// </summary>
    Task<Result<bool>> IsAncestorAsync(
        MonitoredRepositoryId repositoryId,
        CommitSha ancestor,
        CommitSha descendant,
        CancellationToken cancellationToken);
}
