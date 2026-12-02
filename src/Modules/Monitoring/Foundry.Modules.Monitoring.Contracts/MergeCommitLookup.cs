using Foundry.Shared;

namespace Foundry.Modules.Monitoring.Contracts;

/// <summary>Where a pull/merge request landed: the commit on its target branch, or nothing yet.</summary>
public abstract record MergeCommitLookup
{
    private MergeCommitLookup()
    {
    }

    public sealed record Landed(CommitSha Commit) : MergeCommitLookup;

    /// <summary>It has not merged, or the provider named no valid commit for it.</summary>
    public sealed record NotLanded : MergeCommitLookup;
}
