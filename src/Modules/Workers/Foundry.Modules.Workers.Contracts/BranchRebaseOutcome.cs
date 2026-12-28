using System.Text.Json.Serialization;

using Foundry.Shared;

namespace Foundry.Modules.Workers.Contracts;

/// <summary>What the Branch Rebaser's Publisher rebase did to a pull request's branch.</summary>
[JsonConverter(typeof(BranchRebaseOutcomeJsonConverter))]
public abstract record BranchRebaseOutcome
{
    private BranchRebaseOutcome()
    {
    }

    /// <summary>The branch already held the default-branch head; nothing was pushed.</summary>
    public sealed record UpToDate : BranchRebaseOutcome;

    /// <summary>A conflict check found the branch rebases cleanly onto the default branch; nothing was pushed.</summary>
    public sealed record Clean : BranchRebaseOutcome;

    /// <summary>The branch was rebased and pushed; <paramref name="HeadSha"/> is its new head.</summary>
    public sealed record Rebased(CommitSha HeadSha) : BranchRebaseOutcome;

    /// <summary>The rebase conflicted and was aborted; nothing was pushed.</summary>
    public sealed record Conflict : BranchRebaseOutcome;

    /// <summary>The branch moved after the Publisher fetched it, so the lease refused the push.</summary>
    public sealed record StaleHead : BranchRebaseOutcome;

    /// <summary>The provider refused the forced push: the branch is protected from force pushes.</summary>
    public sealed record ForcePushProtected : BranchRebaseOutcome;

    /// <summary>Every commit on the branch was already on the default branch; nothing was pushed.</summary>
    public sealed record AlreadyUpstream : BranchRebaseOutcome;

    /// <summary>The branch does not exist on the remote.</summary>
    public sealed record NotFound : BranchRebaseOutcome;

    /// <summary>The provider refused or rejected the account token, or the repository has no token to use.</summary>
    public sealed record PermissionDenied : BranchRebaseOutcome;

    /// <summary>The rebase failed in a way a later attempt may not: the provider, Docker or the container itself.</summary>
    public sealed record Transient(string Reason) : BranchRebaseOutcome;
}
