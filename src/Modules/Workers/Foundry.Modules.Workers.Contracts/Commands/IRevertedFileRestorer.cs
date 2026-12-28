using Foundry.Modules.Monitoring.Contracts;

namespace Foundry.Modules.Workers.Contracts.Commands;

/// <summary>
/// Restores files the Diff gate reverted once a person allowed them: a request is recorded as the issue's one pending
/// restore, and a runner off the caller's loop runs it through the Publisher's restore mode and raises
/// <see cref="Events.RevertedFilesRestoreCompleted"/>. A pending restore survives a restart.
/// </summary>
public interface IRevertedFileRestorer
{
    /// <summary>
    /// Records a restore of <paramref name="files"/> on <paramref name="branchName"/>, leased on
    /// <paramref name="expectedHeadSha"/>, the head the person allowed them against, and returns at once. While the
    /// issue already has a pending restore, the request is a no-op that returns that restore's id.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// <paramref name="files"/> is empty or lists a path twice, or <paramref name="branchName"/> or
    /// <paramref name="expectedHeadSha"/> is not valid.
    /// </exception>
    Task<RevertedFileRestoreId> RequestAsync(
        MonitoredRepositoryId repositoryId,
        int issueNumber,
        string branchName,
        string expectedHeadSha,
        IReadOnlyList<RevertedFileRestoreFile> files,
        CancellationToken cancellationToken);
}
