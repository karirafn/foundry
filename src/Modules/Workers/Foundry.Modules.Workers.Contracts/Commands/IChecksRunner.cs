using Foundry.Modules.Monitoring.Contracts;

namespace Foundry.Modules.Workers.Contracts.Commands;

/// <summary>
/// Runs a repository's Checks Script against a pull request's head commit in a credential-free container (ADR 0146).
/// Requests are persisted and run one at a time, off the caller's loop; each finished run raises
/// <see cref="Events.ChecksRunFinished"/>.
/// </summary>
public interface IChecksRunner
{
    /// <summary>
    /// Records a Checks Run of <paramref name="headCommit"/> on <paramref name="branchName"/> and returns at once. A
    /// repository has one run per commit: requesting a commit it already has returns that run, in whatever state.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="branchName"/> or <paramref name="headCommit"/> is not valid.</exception>
    Task<ChecksRunId> RequestAsync(
        MonitoredRepositoryId repositoryId,
        int issueNumber,
        string branchName,
        string headCommit,
        CancellationToken cancellationToken);

    /// <summary>
    /// Queues a finished run that could not run for one more attempt, with no further automatic retry.
    /// </summary>
    Task<ChecksRunAgainOutcome> RunAgainAsync(ChecksRunId id, CancellationToken cancellationToken);
}

/// <summary>What <see cref="IChecksRunner.RunAgainAsync"/> did.</summary>
public enum ChecksRunAgainOutcome
{
    /// <summary>The run is queued again.</summary>
    Queued,

    /// <summary>No run has that id.</summary>
    NotFound,

    /// <summary>The run is queued, running, or finished with a result other than could-not-run; nothing changed.</summary>
    NotCouldNotRun,
}
