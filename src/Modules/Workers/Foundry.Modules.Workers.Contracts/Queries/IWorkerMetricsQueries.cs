namespace Foundry.Modules.Workers.Contracts.Queries;

/// <summary>
/// The run figures the improvement roles cite, computed from the terminal worker runs: a completed run by its completion
/// time and a failed run by its failure time. Every window is half-open: it holds <c>from</c> and excludes <c>to</c>.
/// </summary>
public interface IWorkerMetricsQueries
{
    /// <exception cref="ArgumentException"><paramref name="to"/> is not after <paramref name="from"/>.</exception>
    Task<WorkerRunMetrics> GetRunMetricsAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken);

    /// <summary>
    /// One note per friction item of every run <see cref="GetRunMetricsAsync"/> counts for the same window, newest run
    /// first, so grouped by category they number as the <c>workers.friction</c> figures. A run with no recorded friction
    /// yields none.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="to"/> is not after <paramref name="from"/>.</exception>
    Task<IReadOnlyList<FrictionNote>> GetFrictionNotesAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken);

    /// <summary>
    /// Every dispatch pause interval that overlaps the window, open intervals included, oldest first, and when interval
    /// recording began.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="to"/> is not after <paramref name="from"/>.</exception>
    Task<DispatchPauseHistory> GetDispatchPauseIntervalsAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken);

    /// <summary>
    /// The stretches Foundry was not running within the window, clipped to it, oldest first: the gaps between
    /// consecutive Host Sessions, overlapping sessions merged. The latest session is the running process's own, so no
    /// stretch after it is reported, and time before the first session is unknown, not downtime.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="to"/> is not after <paramref name="from"/>.</exception>
    Task<DowntimeHistory> GetDowntimeIntervalsAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken);

    /// <summary>
    /// The slot spans of every role's runs whose container stopped and whose span overlaps the window, and the count of
    /// runs that completed or failed in the window with no recorded container stop. A carried review approval ran no
    /// container, so it is in neither.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="to"/> is not after <paramref name="from"/>.</exception>
    Task<SlotSpanHistory> GetSlotSpansAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken);

    /// <summary>
    /// The review approvals whose run completed in the window, oldest first, each with when its issue's next review
    /// run completed.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="to"/> is not after <paramref name="from"/>.</exception>
    Task<IReadOnlyList<ReviewApproval>> GetReviewApprovalsAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken);

    /// <summary>
    /// For each of <paramref name="issueIds"/> that has one, the change its latest completed review run with review
    /// facts saw, regardless of any window. An issue with no such run is left out.
    /// </summary>
    Task<IReadOnlyList<ReviewedChange>> GetLatestReviewedChangesAsync(
        IReadOnlyCollection<Guid> issueIds,
        CancellationToken cancellationToken);

    /// <summary>
    /// When the earliest worker run of any role and state was created: how far back the run figures reach.
    /// <see langword="null"/> when no run exists.
    /// </summary>
    Task<DateTimeOffset?> GetFirstRunCreatedAtAsync(CancellationToken cancellationToken);
}
