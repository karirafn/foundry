using Foundry.Shared;

namespace Foundry.Modules.Workers.Contracts.Queries;

public interface IWorkerRunQueries
{
    Task<Result<WorkerRunDetail>> GetWorkerRunDetailAsync(
        Guid workerRunId,
        CancellationToken cancellationToken);

    Task<WorkerRunLogResult> GetWorkerRunLogAsync(
        Guid workerRunId,
        CancellationToken cancellationToken);

    /// <summary>
    /// Every run of the issue, of any role, oldest first; empty for an issue with none. Runs created at the same instant
    /// are ordered by run ID.
    /// </summary>
    Task<IReadOnlyList<IssueRunSummary>> GetRunsForIssueAsync(
        Guid issueId,
        CancellationToken cancellationToken);

    Task<IReadOnlyDictionary<Guid, RunAggregate>> GetRunAggregatesForIssuesAsync(
        IReadOnlyCollection<Guid> issueIds,
        CancellationToken cancellationToken);

    /// <summary>
    /// The issue's newest consecutive failed runs whose category is auto-retryable (of any such
    /// <see cref="FailureCategory"/>), up to <paramref name="maxAttempts"/> + 1; the streak breaks on the first run that is not.
    /// </summary>
    Task<int> CountConsecutiveTransientRunsAsync(
        Guid issueId,
        int maxAttempts,
        CancellationToken cancellationToken);

    /// <summary>
    /// When each run in <paramref name="workerRunIds"/> ended, keyed by run ID: the completion time of a completed run or
    /// the failure time of a failed run. A run that is unknown, still running or not yet published is absent.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, DateTimeOffset>> GetRunEndTimesAsync(
        IReadOnlyCollection<Guid> workerRunIds,
        CancellationToken cancellationToken);

    Task<IReadOnlyCollection<WorkerActivity>> GetActiveRunActivityAsync(
        CancellationToken cancellationToken);

    /// <summary>
    /// The phase of each issue's run that is starting, publishing or retrying a publish (ADR 0100), keyed by issue ID.
    /// Issues whose run is in none of these phases are absent.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, WorkerRunPhase>> GetRunPhasesForIssuesAsync(
        IReadOnlyCollection<Guid> issueIds,
        CancellationToken cancellationToken);

    /// <summary>
    /// The subset of <paramref name="issueIds"/> that has a run whose <c>claude</c> container ended with commits not yet
    /// published (publishing, retrying, exhausted or blocked; ADR 0100). Such a run holds no Worker Slot, so the issue
    /// does not count against the Repository Worker Limit.
    /// </summary>
    Task<IReadOnlySet<Guid>> GetIssueIdsWithUnpublishedRunAsync(
        IReadOnlyCollection<Guid> issueIds,
        CancellationToken cancellationToken);

    /// <summary>
    /// The subset of <paramref name="issueIds"/> that has a run holding a Worker Slot: a run from its dispatch
    /// reservation until its <c>claude</c> container stops, of any role, so a finished issue's post-mortem run counts.
    /// </summary>
    Task<IReadOnlySet<Guid>> GetIssueIdsWithSlotHoldingRunAsync(
        IReadOnlyCollection<Guid> issueIds,
        CancellationToken cancellationToken);

    /// <summary>
    /// The subset of <paramref name="issueIds"/> whose run failed to publish and waits for a retry or has exhausted its
    /// retries (ADR 0100). Such a run holds no live process: no container and no Publisher is running for it.
    /// </summary>
    Task<IReadOnlySet<Guid>> GetIssueIdsWaitingForPublishRetryAsync(
        IReadOnlyCollection<Guid> issueIds,
        CancellationToken cancellationToken);
}

/// <summary>
/// Discriminated result for the worker run log query.
/// </summary>
public abstract class WorkerRunLogResult
{
    private WorkerRunLogResult() { }

    /// <summary>The worker run was not found.</summary>
    public sealed class RunNotFound : WorkerRunLogResult;

    /// <summary>The run exists but has no stored log output (e.g. active or completed without output).</summary>
    public sealed class NoLog : WorkerRunLogResult;

    /// <summary>The run has a stored Run Transcript, already rendered.</summary>
    public sealed class TranscriptAvailable(string transcript) : WorkerRunLogResult
    {
        public string Transcript { get; } = transcript;
    }

    /// <summary>The run is a finished run with stored container output but no Run Transcript.</summary>
    public sealed class LogAvailable(string logText) : WorkerRunLogResult
    {
        public string LogText { get; } = logText;
    }
}
