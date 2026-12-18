using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;

namespace Foundry.Modules.Workers.Domain.Entities;

/// <summary>Where a restore request stands: waiting for, or in, the Publisher, or finished with an outcome.</summary>
public enum PendingRestoreStatus
{
    Pending,
    Pushed,
    Refused,
    Failed,
}

/// <summary>
/// A person's request to restore files the Diff gate reverted on an issue's branch, leased on the head they allowed them
/// against. An issue has at most one <see cref="PendingRestoreStatus.Pending"/> request; it stays pending, and is run
/// again after a restart, until the Publisher's restore mode reports an outcome.
/// </summary>
public sealed class PendingRestore
{
    // Private parameterless constructor for EF Core materialization.
    private PendingRestore()
    {
    }

    public RevertedFileRestoreId Id { get; private set; }

    public MonitoredRepositoryId RepositoryId { get; private set; }

    public int IssueNumber { get; private set; }

    public BranchName Branch { get; private set; }

    /// <summary>The head the person allowed the files against; the push is leased on it and never retried.</summary>
    public CommitSha ExpectedHead { get; private set; }

    public IReadOnlyList<RevertedFileRestoreFile> Files { get; private set; } = [];

    public DateTimeOffset RequestedAt { get; private set; }

    public PendingRestoreStatus Status { get; private set; }

    /// <summary>What the Publisher did; <see langword="null"/> while the request is pending.</summary>
    public RevertedFilesRestoreOutcome? Outcome { get; private set; }

    public DateTimeOffset? CompletedAt { get; private set; }

    public static PendingRestore Request(
        MonitoredRepositoryId repositoryId,
        int issueNumber,
        BranchName branch,
        CommitSha expectedHead,
        IReadOnlyList<RevertedFileRestoreFile> files,
        DateTimeOffset requestedAt)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(issueNumber);

        if (files.Count == 0)
        {
            throw new ArgumentException("A restore restores at least one file.", nameof(files));
        }

        if (files.DistinctBy(file => file.Path, StringComparer.Ordinal).Count() != files.Count)
        {
            throw new ArgumentException("A restore lists each path once.", nameof(files));
        }

        return new PendingRestore
        {
            Id = RevertedFileRestoreId.New(),
            RepositoryId = repositoryId,
            IssueNumber = issueNumber,
            Branch = branch,
            ExpectedHead = expectedHead,
            Files = [.. files],
            RequestedAt = requestedAt,
            Status = PendingRestoreStatus.Pending,
        };
    }

    /// <summary>
    /// Records a request refused before the Publisher ran because <paramref name="refusals"/> name files Foundry holds no
    /// identity for: it restores nothing and finishes at once, so the issue's newest request shows why.
    /// </summary>
    public static PendingRestore RefuseUnresolved(
        MonitoredRepositoryId repositoryId,
        int issueNumber,
        BranchName branch,
        CommitSha expectedHead,
        IReadOnlyList<RevertedFileRestoreRefusal> refusals,
        DateTimeOffset requestedAt)
    {
        ArgumentNullException.ThrowIfNull(refusals);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(issueNumber);

        if (refusals.Count == 0)
        {
            throw new ArgumentException("A refused request names at least one refusal.", nameof(refusals));
        }

        return new PendingRestore
        {
            Id = RevertedFileRestoreId.New(),
            RepositoryId = repositoryId,
            IssueNumber = issueNumber,
            Branch = branch,
            ExpectedHead = expectedHead,
            Files = [],
            RequestedAt = requestedAt,
            Status = PendingRestoreStatus.Refused,
            Outcome = new RevertedFilesRestoreOutcome.Refused([.. refusals]),
            CompletedAt = requestedAt,
        };
    }

    /// <summary>Records what the Publisher did; a request finishes once.</summary>
    public void Complete(RevertedFilesRestoreOutcome outcome, DateTimeOffset completedAt)
    {
        ArgumentNullException.ThrowIfNull(outcome);

        if (Status != PendingRestoreStatus.Pending)
        {
            throw new InvalidOperationException($"Restore {Id.Value} already finished as {Status}.");
        }

        Status = outcome switch
        {
            RevertedFilesRestoreOutcome.Pushed => PendingRestoreStatus.Pushed,
            RevertedFilesRestoreOutcome.Refused => PendingRestoreStatus.Refused,
            RevertedFilesRestoreOutcome.Failed => PendingRestoreStatus.Failed,
            _ => throw new ArgumentException($"Unknown restore outcome {outcome.GetType().Name}.", nameof(outcome)),
        };
        Outcome = outcome;
        CompletedAt = completedAt;
    }
}
