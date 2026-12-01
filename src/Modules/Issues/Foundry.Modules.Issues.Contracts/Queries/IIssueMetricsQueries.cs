namespace Foundry.Modules.Issues.Contracts;

/// <summary>
/// The lifecycle figures the improvement roles cite, computed from the issues' step transition log and clarification
/// log. Every window is half-open: it holds <c>from</c> and excludes <c>to</c>.
/// </summary>
public interface IIssueMetricsQueries
{
    /// <exception cref="ArgumentException"><paramref name="to"/> is not after <paramref name="from"/>.</exception>
    Task<IssueLifecycleMetrics> GetLifecycleMetricsAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken);

    /// <summary>
    /// The issues that entered <c>completed</c> in the window, newest first (<see cref="IssueMetricIds.CompletedIssues"/>).
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="to"/> is not after <paramref name="from"/>.</exception>
    Task<IReadOnlyList<IssueId>> GetCompletedIssueIdsAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken);
}
