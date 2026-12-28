namespace Foundry.Modules.Workers.Contracts.Queries;

/// <summary>Reads what holds a queued Checks Run (ADR 0146).</summary>
public interface IChecksRunWaitQueries
{
    /// <summary>
    /// What the run with <paramref name="id"/> waits for; <see langword="null"/> when no such run is queued.
    /// </summary>
    Task<ChecksRunWait?> GetWaitAsync(ChecksRunId id, CancellationToken cancellationToken);
}
