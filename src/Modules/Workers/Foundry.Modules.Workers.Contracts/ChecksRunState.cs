namespace Foundry.Modules.Workers.Contracts;

/// <summary>A Checks Run's commit and where the run stands.</summary>
public sealed record ChecksRunSnapshot(
    ChecksRunId Id,
    Guid RepositoryId,
    int IssueNumber,
    string Branch,
    string HeadCommit,
    DateTimeOffset RequestedAt,
    ChecksRunState State);

/// <summary>Where a Checks Run stands: waiting for its turn, running, or finished with a result.</summary>
public abstract record ChecksRunState
{
    private ChecksRunState()
    {
    }

    /// <summary>The run waits for its turn, for Docker, for the worker image or for its provider host.</summary>
    public sealed record Queued : ChecksRunState;

    /// <summary>The run's container is being prepared or is running the Checks Script.</summary>
    public sealed record Running(DateTimeOffset StartedAt) : ChecksRunState;

    /// <summary>
    /// The run finished with <paramref name="Result"/> after <paramref name="Duration"/>; <paramref name="LogTail"/> is
    /// the end of its output, redacted.
    /// </summary>
    public sealed record Finished(
        ChecksRunResult Result,
        DateTimeOffset FinishedAt,
        TimeSpan Duration,
        string LogTail) : ChecksRunState;
}
