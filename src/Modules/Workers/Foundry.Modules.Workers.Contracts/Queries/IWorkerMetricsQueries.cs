namespace Foundry.Modules.Workers.Contracts.Queries;

/// <summary>
/// The run figures the improvement roles cite, computed from the terminal worker runs: a completed run by its completion
/// time and a failed run by its failure time. Every window is half-open: it holds <c>from</c> and excludes <c>to</c>.
/// </summary>
public interface IWorkerMetricsQueries
{
    /// <exception cref="ArgumentException"><paramref name="to"/> is not after <paramref name="from"/>.</exception>
    Task<WorkerRunMetrics> GetRunMetricsAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken);
}
