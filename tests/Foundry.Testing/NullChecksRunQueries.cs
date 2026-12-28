using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;

namespace Foundry.Testing;

/// <summary>Finds no Checks Run, as for a repository whose provider runs the checks.</summary>
public sealed class NullChecksRunQueries : IChecksRunQueries, IChecksRunWaitQueries
{
    public Task<ChecksRunSnapshot?> GetAsync(ChecksRunId id, CancellationToken cancellationToken) =>
        Task.FromResult<ChecksRunSnapshot?>(null);

    public Task<ChecksRunSnapshot?> FindAsync(
        MonitoredRepositoryId repositoryId,
        string headCommit,
        CancellationToken cancellationToken) =>
        Task.FromResult<ChecksRunSnapshot?>(null);

    public Task<ChecksRunSnapshot?> FindNewestAsync(
        MonitoredRepositoryId repositoryId,
        int issueNumber,
        CancellationToken cancellationToken) =>
        Task.FromResult<ChecksRunSnapshot?>(null);

    public Task<ChecksRunWait?> GetWaitAsync(ChecksRunId id, CancellationToken cancellationToken) =>
        Task.FromResult<ChecksRunWait?>(null);
}
