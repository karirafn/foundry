using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;

namespace Foundry.Modules.Workers.Features.Publisher.Restore;

/// <summary>What one run of the Publisher's restore mode did with the files a person allowed.</summary>
internal abstract record RestoreOutcome
{
    private RestoreOutcome()
    {
    }

    /// <summary>One commit restoring <paramref name="Files"/> files was pushed; <paramref name="Head"/> is the new head.</summary>
    public sealed record Pushed(CommitSha Head, int Files) : RestoreOutcome;

    /// <summary>A check failed, so nothing was pushed; <paramref name="Reasons"/> names each failing check.</summary>
    public sealed record Refused(IReadOnlyList<RevertedFileRestoreRefusal> Reasons) : RestoreOutcome
    {
        public bool Equals(Refused? other) => other is not null && Reasons.SequenceEqual(other.Reasons);

        public override int GetHashCode() => Reasons.Aggregate(0, HashCode.Combine);
    }

    /// <summary>
    /// The restore failed: the Publisher's classified failure, or a container that could not run, timed out or reported
    /// no result.
    /// </summary>
    public sealed record Failed(string Detail) : RestoreOutcome;
}
