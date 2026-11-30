using Foundry.Modules.Monitoring.Contracts;

namespace Foundry.Modules.Workers.Contracts.Commands;

/// <summary>
/// The Branch Rebaser: rebases one pull request's branch onto the default branch through the Publisher's rebase mode,
/// off the caller's loop, and raises <see cref="Events.BranchRebaseCompleted"/> with the outcome.
/// </summary>
public interface IBranchRebaser
{
    /// <summary>
    /// Queues a rebase of <paramref name="branchName"/> for the <c>RebasePending</c> episode that issue
    /// <paramref name="issueNumber"/> entered at <paramref name="enteredRebasePendingAt"/>, and returns at once. A request
    /// for an episode already queued or running is a no-op. Requests are held in memory, so one lost to a restart is
    /// the caller's to send again.
    /// </summary>
    Task RequestAsync(
        MonitoredRepositoryId repositoryId,
        int issueNumber,
        DateTimeOffset enteredRebasePendingAt,
        string branchName,
        CancellationToken cancellationToken);
}
