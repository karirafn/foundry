namespace Foundry.Modules.Workers.Contracts;

/// <summary>
/// What a queued Checks Run waits for, the first condition that holds it in the order the checks dispatcher checks
/// them (ADR 0146).
/// </summary>
public abstract record ChecksRunWait
{
    private ChecksRunWait()
    {
    }

    /// <summary>Docker is unavailable, so no run launches.</summary>
    public sealed record Docker : ChecksRunWait;

    /// <summary>The worker image is building or failed, or no role catalog is loaded yet.</summary>
    public sealed record WorkerImage : ChecksRunWait;

    /// <summary>The run's repository is on a paused provider host.</summary>
    public sealed record ProviderHost : ChecksRunWait;

    /// <summary>
    /// The run waits for another repository issue's run: the one running, or an older queued one ahead of it.
    /// </summary>
    public sealed record ChecksRun(Guid RepositoryId, int IssueNumber) : ChecksRunWait;

    /// <summary>Nothing holds the run; the next dispatcher pass starts it.</summary>
    public sealed record StartingShortly : ChecksRunWait;
}
