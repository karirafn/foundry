using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;

namespace Foundry.UnitTests.Modules.Issues.Features.IssuesModuleTests;

/// <summary>An <see cref="IReviewConflictQueries"/> answering from <see cref="Waits"/> and recording each read.</summary>
internal sealed class RecordingReviewConflictQueries : IReviewConflictQueries
{
    /// <summary>The holder each issue number's conflict fix waits for.</summary>
    public Dictionary<int, int> Waits { get; } = [];

    public List<(MonitoredRepositoryId RepositoryId, int IssueNumber, string? Head)> Reads { get; } = [];

    public List<IReadOnlyCollection<(MonitoredRepositoryId RepositoryId, int IssueNumber, string? Head)>> BatchReads { get; } = [];

    public Task<int?> GetConflictWaitsForAsync(
        MonitoredRepositoryId repositoryId,
        int issueNumber,
        string? pullRequestHeadSha,
        CancellationToken cancellationToken)
    {
        Reads.Add((repositoryId, issueNumber, pullRequestHeadSha));
        return Task.FromResult(Waits.TryGetValue(issueNumber, out int holder) ? holder : (int?)null);
    }

    public Task<IReadOnlyDictionary<(MonitoredRepositoryId RepositoryId, int IssueNumber), int>> GetConflictWaitsAsync(
        IReadOnlyCollection<(MonitoredRepositoryId RepositoryId, int IssueNumber, string? PullRequestHeadSha)> issues,
        CancellationToken cancellationToken)
    {
        BatchReads.Add(issues);
        Dictionary<(MonitoredRepositoryId RepositoryId, int IssueNumber), int> waits = issues
            .Where(i => Waits.ContainsKey(i.IssueNumber))
            .ToDictionary(i => (i.RepositoryId, i.IssueNumber), i => Waits[i.IssueNumber]);
        return Task.FromResult<IReadOnlyDictionary<(MonitoredRepositoryId RepositoryId, int IssueNumber), int>>(waits);
    }
}
