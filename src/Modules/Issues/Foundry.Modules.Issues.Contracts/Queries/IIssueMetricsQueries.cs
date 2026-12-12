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

    /// <summary>
    /// How many issues are finished — completed, publish failed, or failed with no automatic retry left — and entered
    /// that state at or after <paramref name="since"/>; every finished issue counts when <paramref name="since"/> is
    /// <see langword="null"/>.
    /// </summary>
    Task<int> CountFinishedIssuesAsync(DateTimeOffset? since, CancellationToken cancellationToken);

    /// <summary>
    /// The ready stays that started and were claimed in the window (<c>from</c> &lt;= started, claimed &lt; <c>to</c>),
    /// oldest first. A ready run that ends in anything other than a claim, or is still open, is left out.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="to"/> is not after <paramref name="from"/>.</exception>
    Task<IReadOnlyList<ReadyStay>> GetReadyStaysAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken);

    /// <summary>
    /// The person review history of each of <paramref name="issueIds"/> that has a transition log, over the whole log
    /// regardless of any window.
    /// </summary>
    Task<IReadOnlyList<PersonReviewHistory>> GetPersonReviewHistoryAsync(
        IReadOnlyCollection<IssueId> issueIds,
        CancellationToken cancellationToken);

    /// <summary>
    /// The flow facts of every issue that started in the window or is completed with its completion in the window,
    /// regardless of when its other times fall.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="to"/> is not after <paramref name="from"/>.</exception>
    Task<IReadOnlyList<IssueFlowFacts>> GetFlowFactsAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken);

    /// <summary>
    /// The issues that completed in the window with their pull request merged, newest first. An issue closed without a
    /// merge is left out.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="to"/> is not after <paramref name="from"/>.</exception>
    Task<IReadOnlyList<MergedIssue>> GetMergedIssuesAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken);

    /// <summary>
    /// When the earliest step transition row was entered: how far back the lifecycle figures reach.
    /// <see langword="null"/> when the transition log is empty.
    /// </summary>
    Task<DateTimeOffset?> GetFirstTransitionAtAsync(CancellationToken cancellationToken);
}
