using System.Text.Json.Serialization;

using Foundry.Shared;

namespace Foundry.Modules.Workers.Contracts;

/// <summary>What the Publisher's restore mode did with the files a person allowed.</summary>
[JsonConverter(typeof(RevertedFilesRestoreOutcomeJsonConverter))]
public abstract record RevertedFilesRestoreOutcome
{
    private RevertedFilesRestoreOutcome()
    {
    }

    /// <summary>One commit restored <paramref name="Files"/> files and was pushed; <paramref name="Head"/> is the new head.</summary>
    public sealed record Pushed(CommitSha Head, int Files) : RevertedFilesRestoreOutcome;

    /// <summary>A check failed, so nothing was pushed; <paramref name="Reasons"/> names each failing check.</summary>
    public sealed record Refused(IReadOnlyList<RevertedFileRestoreRefusal> Reasons) : RevertedFilesRestoreOutcome
    {
        public bool Equals(Refused? other) => other is not null && Reasons.SequenceEqual(other.Reasons);

        public override int GetHashCode() => Reasons.Aggregate(0, HashCode.Combine);
    }

    /// <summary>The restore could not finish: the provider, Docker, the container or the account; nothing is known pushed.</summary>
    public sealed record Failed(string Detail) : RevertedFilesRestoreOutcome;
}
