using Foundry.Modules.Monitoring.Contracts;

namespace Foundry.Modules.Workers.Contracts.Queries;

/// <summary>What a person can allow of the files the Diff gate reverted on an issue, and how their last request went.</summary>
public interface IRevertedFileRestoreQueries
{
    /// <summary>The state of the issue's newest restore request; <see cref="RevertedFileRestoreStatus.None"/> when there is nothing to show.</summary>
    Task<RevertedFileRestoreStatus> GetAsync(
        MonitoredRepositoryId repositoryId,
        int issueNumber,
        CancellationToken cancellationToken);

    /// <summary>
    /// One offer per path in <paramref name="paths"/> that the issue's newest run reverting it recorded with its identity,
    /// in the order of <paramref name="paths"/>. A path no run reverted, or whose newest record lacks the identity, is left out.
    /// </summary>
    Task<IReadOnlyList<RevertedFileOffer>> GetOffersAsync(
        MonitoredRepositoryId repositoryId,
        int issueNumber,
        IReadOnlyCollection<string> paths,
        CancellationToken cancellationToken);
}

/// <summary>The state of an issue's newest restore request.</summary>
public abstract record RevertedFileRestoreStatus
{
    private RevertedFileRestoreStatus()
    {
    }

    /// <summary>
    /// No request, or the newest one pushed: a pushed restore moved the pull request's head, so the issue has left
    /// <c>review</c> through the head-moved path and there is nothing left to show.
    /// </summary>
    public sealed record None : RevertedFileRestoreStatus;

    /// <summary>A request for <paramref name="Files"/> files waits for, or is in, the Publisher.</summary>
    public sealed record Pending(DateTimeOffset RequestedAt, int Files) : RevertedFileRestoreStatus;

    /// <summary>The Publisher pushed nothing because a check failed; <paramref name="Reasons"/> names each.</summary>
    public sealed record Refused(IReadOnlyList<RevertedFileRestoreRefusal> Reasons) : RevertedFileRestoreStatus
    {
        public bool Equals(Refused? other) => other is not null && Reasons.SequenceEqual(other.Reasons);

        public override int GetHashCode() => Reasons.Aggregate(0, HashCode.Combine);
    }

    /// <summary>The restore could not finish; <paramref name="Detail"/> says why.</summary>
    public sealed record Failed(string Detail) : RevertedFileRestoreStatus;
}

/// <summary>
/// A reverted file a person can allow, as the newest run reverting it recorded it: <paramref name="Reason"/> is
/// <c>binary</c> or <c>oversized</c>, and <paramref name="FileUrl"/> links to the reverted bytes at the run commit, or is
/// <see langword="null"/> when the run has no pull request to derive it from.
/// </summary>
public sealed record RevertedFileOffer(
    string Path,
    string Reason,
    long SizeBytes,
    string Sha256,
    string BlobId,
    string Mode,
    string? RestoredBlobId,
    string? FileUrl);
