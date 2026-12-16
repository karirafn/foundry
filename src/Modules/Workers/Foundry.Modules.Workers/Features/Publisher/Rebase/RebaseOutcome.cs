using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Shared;

namespace Foundry.Modules.Workers.Features.Publisher.Rebase;

/// <summary>What one run of the Publisher's rebase mode did to a pull request's branch.</summary>
internal abstract record RebaseOutcome
{
    private RebaseOutcome()
    {
    }

    /// <summary>The branch already held the default-branch head; nothing was pushed.</summary>
    public sealed record UpToDate : RebaseOutcome;

    /// <summary>A check-only run found the rebase clean, or every commit already upstream; nothing was pushed.</summary>
    public sealed record Clean : RebaseOutcome;

    /// <summary>The branch was rebased and pushed with a lease; <paramref name="Head"/> is its new head.</summary>
    public sealed record Rebased(CommitSha Head) : RebaseOutcome;

    /// <summary>The rebase conflicted and was aborted; nothing was pushed.</summary>
    public sealed record Conflict : RebaseOutcome;

    /// <summary>Every commit on the branch was already on the default branch; nothing was pushed.</summary>
    public sealed record AlreadyUpstream : RebaseOutcome;

    /// <summary>The branch moved after the Publisher fetched it, so the lease refused the push.</summary>
    public sealed record StaleHead : RebaseOutcome;

    /// <summary>The provider refused the forced push (a branch protected from force pushes).</summary>
    public sealed record ForcePushProtected : RebaseOutcome;

    /// <summary>The branch does not exist on the remote.</summary>
    public sealed record NotFound : RebaseOutcome;

    /// <summary>
    /// The rebase failed: the Publisher's classified failure, or a container that could not run, timed out or reported
    /// no result (<see cref="PublishFailureKind.Transient"/>).
    /// </summary>
    public sealed record Failed(string Reason, PublishFailureKind Kind) : RebaseOutcome;
}
