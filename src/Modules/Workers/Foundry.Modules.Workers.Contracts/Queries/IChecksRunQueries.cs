using Foundry.Modules.Monitoring.Contracts;

namespace Foundry.Modules.Workers.Contracts.Queries;

/// <summary>Reads Checks Runs (ADR 0146).</summary>
public interface IChecksRunQueries
{
    /// <summary>The run with <paramref name="id"/>; <see langword="null"/> when there is none.</summary>
    Task<ChecksRunSnapshot?> GetAsync(ChecksRunId id, CancellationToken cancellationToken);

    /// <summary>The repository's run of <paramref name="headCommit"/>; <see langword="null"/> when none was requested.</summary>
    Task<ChecksRunSnapshot?> FindAsync(
        MonitoredRepositoryId repositoryId,
        string headCommit,
        CancellationToken cancellationToken);

    /// <summary>
    /// The repository issue's most recently requested run; <see langword="null"/> when none was requested.
    /// </summary>
    Task<ChecksRunSnapshot?> FindNewestAsync(
        MonitoredRepositoryId repositoryId,
        int issueNumber,
        CancellationToken cancellationToken);
}
