using Foundry.Modules.Monitoring.Contracts;

namespace Foundry.Modules.Workers.Contracts.Commands;

/// <summary>
/// The Branch Rebaser: rebases one pull request's branch onto the default branch through the Publisher's rebase mode,
/// or only checks whether it would rebase cleanly, off the caller's loop, and raises
/// <see cref="Events.BranchRebaseCompleted"/> with the outcome. Requests are held in memory, so one lost to a restart
/// is the caller's to send again.
/// </summary>
public interface IBranchRebaser
{
    /// <summary>
    /// Queues a rebase of <paramref name="branchName"/> for the <c>RebasePending</c> episode that issue
    /// <paramref name="issueNumber"/> entered at <paramref name="enteredRebasePendingAt"/>, and returns at once. A request
    /// for an episode already queued or running is a no-op.
    /// </summary>
    Task RequestAsync(
        MonitoredRepositoryId repositoryId,
        int issueNumber,
        DateTimeOffset enteredRebasePendingAt,
        string branchName,
        CancellationToken cancellationToken);

    /// <summary>
    /// Queues a conflict check of <paramref name="branchName"/>: the rebase runs but nothing is pushed, so the check
    /// starts no CI. Its <see cref="Events.BranchRebaseCompleted"/> carries <paramref name="checkKey"/>, an opaque value
    /// the caller matches the result by, and an outcome of clean, up to date, conflict, not found, permission denied or
    /// transient. A request for a (repository, issue, <paramref name="checkKey"/>) already queued or running is a no-op.
    /// </summary>
    Task RequestCheckAsync(
        MonitoredRepositoryId repositoryId,
        int issueNumber,
        string branchName,
        string checkKey,
        CancellationToken cancellationToken);
}
