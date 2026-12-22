using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;

namespace Foundry.Modules.Workers.Domain.Entities;

/// <summary>Where a <see cref="ChecksRun"/> stands.</summary>
public enum ChecksRunStatus
{
    Queued,
    Running,
    Finished,
}

/// <summary>
/// A repository's Checks Script run against one pull request head commit (ADR 0146). A repository has one run per
/// commit. A could-not-run result is retried once automatically before it is final; a person may run a final
/// could-not-run result again, once.
/// </summary>
public sealed class ChecksRun
{
    // Private parameterless constructor for EF Core materialization.
    private ChecksRun()
    {
    }

    public ChecksRunId Id { get; private set; }

    public MonitoredRepositoryId RepositoryId { get; private set; }

    public int IssueNumber { get; private set; }

    public BranchName Branch { get; private set; }

    public CommitSha HeadCommit { get; private set; }

    public DateTimeOffset RequestedAt { get; private set; }

    public ChecksRunStatus Status { get; private set; }

    /// <summary>Whether a could-not-run result still re-queues the run once before it is final.</summary>
    public bool AutomaticRetryAvailable { get; private set; }

    /// <summary>When the current or last attempt started; <see langword="null"/> before the first.</summary>
    public DateTimeOffset? StartedAt { get; private set; }

    /// <summary>
    /// The hash of the running attempt's Run Source Token (ADR 0112); cleared when the attempt ends, so the Package
    /// Source Proxy accepts the token only while the run is running.
    /// </summary>
    public RunSourceTokenHash? SourceTokenHash { get; private set; }

    public ChecksRunResult? Result { get; private set; }

    public DateTimeOffset? FinishedAt { get; private set; }

    /// <summary>The end of the finished attempt's output, redacted.</summary>
    public string? LogTail { get; private set; }

    public static ChecksRun Request(
        MonitoredRepositoryId repositoryId,
        int issueNumber,
        BranchName branch,
        CommitSha headCommit,
        DateTimeOffset requestedAt)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(issueNumber);

        return new ChecksRun
        {
            Id = ChecksRunId.New(),
            RepositoryId = repositoryId,
            IssueNumber = issueNumber,
            Branch = branch,
            HeadCommit = headCommit,
            RequestedAt = requestedAt,
            Status = ChecksRunStatus.Queued,
            AutomaticRetryAvailable = true,
        };
    }

    /// <summary>Starts an attempt whose container presents the token hashing to <paramref name="sourceTokenHash"/>.</summary>
    public void Start(RunSourceTokenHash sourceTokenHash, DateTimeOffset startedAt)
    {
        if (Status != ChecksRunStatus.Queued)
        {
            throw new InvalidOperationException($"Checks run {Id.Value} is {Status}, not queued.");
        }

        Status = ChecksRunStatus.Running;
        StartedAt = startedAt;
        SourceTokenHash = sourceTokenHash;
        Result = null;
        FinishedAt = null;
        LogTail = null;
    }

    /// <summary>
    /// Ends the running attempt with <paramref name="result"/>. A could-not-run result while the automatic retry is
    /// still available queues the run again and returns <see langword="false"/>; any other ending finishes the run and
    /// returns <see langword="true"/>.
    /// </summary>
    public bool End(ChecksRunResult result, string logTail, DateTimeOffset endedAt)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(logTail);

        if (Status != ChecksRunStatus.Running)
        {
            throw new InvalidOperationException($"Checks run {Id.Value} is {Status}, not running.");
        }

        SourceTokenHash = null;

        if (result is ChecksRunResult.CouldNotRun && AutomaticRetryAvailable)
        {
            AutomaticRetryAvailable = false;
            Status = ChecksRunStatus.Queued;
            return false;
        }

        Status = ChecksRunStatus.Finished;
        Result = result;
        FinishedAt = endedAt;
        LogTail = logTail;
        return true;
    }

    /// <summary>
    /// Queues a run a restart interrupted, so it runs again; the interrupted attempt does not use up the automatic
    /// retry.
    /// </summary>
    public void Interrupt()
    {
        if (Status != ChecksRunStatus.Running)
        {
            throw new InvalidOperationException($"Checks run {Id.Value} is {Status}, not running.");
        }

        Status = ChecksRunStatus.Queued;
        SourceTokenHash = null;
    }

    /// <summary>
    /// Queues a finished could-not-run run for one more attempt, with no automatic retry after it; returns
    /// <see langword="false"/> and changes nothing for any other run.
    /// </summary>
    public bool RunAgain()
    {
        if (Status != ChecksRunStatus.Finished || Result is not ChecksRunResult.CouldNotRun)
        {
            return false;
        }

        Status = ChecksRunStatus.Queued;
        AutomaticRetryAvailable = false;
        return true;
    }

    /// <summary>How long the finished attempt ran.</summary>
    public TimeSpan? Duration => FinishedAt - StartedAt;
}
