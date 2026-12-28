using Foundry.Modules.Monitoring.Contracts;

namespace Foundry.Modules.Issues.Contracts;

/// <summary>Finds an issue by the number its provider gave it, for a module that knows only that number.</summary>
public interface IIssueIdQueries
{
    /// <summary>The id of issue <paramref name="issueNumber"/> of the repository; <see langword="null"/> when Foundry tracks no such issue.</summary>
    Task<IssueId?> FindAsync(MonitoredRepositoryId repositoryId, int issueNumber, CancellationToken cancellationToken);
}
