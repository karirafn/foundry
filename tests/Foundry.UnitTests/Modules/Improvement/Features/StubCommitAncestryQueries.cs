using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Shared;

namespace Foundry.UnitTests.Modules.Improvement.Features;

/// <summary>Answers merge commit reads and ancestry compares from fixed tables, and records the compares asked.</summary>
internal sealed class StubCommitAncestryQueries : ICommitAncestryQueries
{
    public Result<MergeCommitLookup> MergeCommit { get; set; } = Result<MergeCommitLookup>.Ok(new MergeCommitLookup.NotLanded());

    public List<(MonitoredRepositoryId RepositoryId, string PullRequestUrl)> MergeCommitReads { get; } = [];

    /// <summary>The descendants that contain the ancestor; any other commit does not, unless it is in <see cref="Failing"/>.</summary>
    public HashSet<CommitSha> Containing { get; } = [];

    public HashSet<CommitSha> Failing { get; } = [];

    public List<(MonitoredRepositoryId RepositoryId, CommitSha Ancestor, CommitSha Descendant)> Compares { get; } = [];

    public Task<Result<MergeCommitLookup>> GetMergeCommitAsync(
        MonitoredRepositoryId repositoryId,
        string pullRequestUrl,
        CancellationToken cancellationToken)
    {
        MergeCommitReads.Add((repositoryId, pullRequestUrl));
        return Task.FromResult(MergeCommit);
    }

    public Task<Result<bool>> IsAncestorAsync(
        MonitoredRepositoryId repositoryId,
        CommitSha ancestor,
        CommitSha descendant,
        CancellationToken cancellationToken)
    {
        Compares.Add((repositoryId, ancestor, descendant));
        return Task.FromResult(Failing.Contains(descendant)
            ? Result<bool>.Fail(new Error("Provider.Transient", "The provider is unavailable."))
            : Result<bool>.Ok(Containing.Contains(descendant)));
    }
}
