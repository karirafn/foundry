namespace Foundry.Modules.Monitoring.Contracts.Queries;

/// <summary>
/// Reads whether a review issue's conflict fix waits for another pull request's fix: the review conflict check fixes
/// one conflicting pull request per repository at a time, and the one being fixed holds the repository's slot.
/// </summary>
public interface IReviewConflictQueries
{
    /// <summary>
    /// The issue number of the slot holder that the conflict fix of <paramref name="issueNumber"/> waits for, or
    /// <see langword="null"/> when its last check of <paramref name="pullRequestHeadSha"/> found no conflict, it holds the
    /// slot itself, or no other issue holds it.
    /// </summary>
    Task<int?> GetConflictWaitsForAsync(
        MonitoredRepositoryId repositoryId,
        int issueNumber,
        string? pullRequestHeadSha,
        CancellationToken cancellationToken);

    /// <summary>
    /// <see cref="GetConflictWaitsForAsync"/> for each of <paramref name="issues"/> at once, keyed by repository and
    /// issue number; an issue whose fix waits for no other is left out.
    /// </summary>
    Task<IReadOnlyDictionary<(MonitoredRepositoryId RepositoryId, int IssueNumber), int>> GetConflictWaitsAsync(
        IReadOnlyCollection<(MonitoredRepositoryId RepositoryId, int IssueNumber, string? PullRequestHeadSha)> issues,
        CancellationToken cancellationToken);
}
