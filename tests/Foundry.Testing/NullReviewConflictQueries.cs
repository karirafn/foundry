using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;

namespace Foundry.Testing;

/// <summary>An <see cref="IReviewConflictQueries"/> with no conflict check rows: no issue waits for a conflict fix.</summary>
public sealed class NullReviewConflictQueries : IReviewConflictQueries
{
    public Task<int?> GetConflictWaitsForAsync(
        MonitoredRepositoryId repositoryId,
        int issueNumber,
        string? pullRequestHeadSha,
        CancellationToken cancellationToken) =>
        Task.FromResult<int?>(null);
}
