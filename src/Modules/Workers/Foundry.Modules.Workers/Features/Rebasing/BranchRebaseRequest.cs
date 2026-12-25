using Foundry.Modules.Monitoring.Contracts;
using Foundry.Shared;

namespace Foundry.Modules.Workers.Features.Rebasing;

/// <summary>What a queued request is for, and the key a repeated request is recognised by.</summary>
internal abstract record BranchRebaseKey
{
    private BranchRebaseKey()
    {
    }

    public abstract MonitoredRepositoryId RepositoryId { get; init; }

    public abstract int IssueNumber { get; init; }

    /// <summary>A rebase for one <c>RebasePending</c> episode of an issue.</summary>
    public sealed record RebaseEpisode(
        MonitoredRepositoryId RepositoryId,
        int IssueNumber,
        DateTimeOffset EnteredRebasePendingAt) : BranchRebaseKey;

    /// <summary>A conflict check that pushes nothing, keyed by the caller's opaque <paramref name="CheckKey"/>.</summary>
    public sealed record CheckEpisode(
        MonitoredRepositoryId RepositoryId,
        int IssueNumber,
        string CheckKey) : BranchRebaseKey;
}

/// <summary>A queued request to rebase or check <paramref name="Branch"/> for <paramref name="Episode"/>.</summary>
internal sealed record BranchRebaseRequest(BranchRebaseKey Episode, BranchName Branch);
