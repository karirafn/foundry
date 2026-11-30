using Foundry.Modules.Monitoring.Contracts;

namespace Foundry.Modules.Monitoring.Domain.Entities;

/// <summary>
/// The persisted progress of one Foundry rebase (ADR 0087), keyed by repository and issue number and scoped to one
/// rebase-pending episode (<see cref="EnteredRebasePendingAt"/>). Persisting it lets the rebase step and the Branch
/// Rebaser's completion handler share the episode across a host restart: when the rebase was requested, the
/// stale-head and transient-failure budgets, and the backoff.
/// </summary>
public sealed class PendingRebase
{
    /// <summary>Transient failures tolerated before the rebase resolves <c>Skipped(provider-error)</c>.</summary>
    public const int MaxTransientFailures = 5;

    /// <summary>
    /// How long the step waits for a requested rebase to complete before it sends the request again: the Publisher's
    /// own run timeout, so a request still running is never re-sent, and one lost to a restart is.
    /// </summary>
    public static readonly TimeSpan LostRequestTimeout = TimeSpan.FromMinutes(15);

    private static readonly TimeSpan BaseBackoff = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromMinutes(10);

    // Private parameterless constructor for EF Core materialization.
    private PendingRebase()
    {
    }

    public MonitoredRepositoryId MonitoredRepositoryId { get; private set; }

    public int IssueNumber { get; private set; }

    /// <summary>When the issue entered rebase-pending; a different value means a new episode.</summary>
    public DateTimeOffset EnteredRebasePendingAt { get; private set; }

    /// <summary>When the step last asked the Branch Rebaser to rebase the branch.</summary>
    public DateTimeOffset? RequestedAt { get; private set; }

    public int TransientFailures { get; private set; }

    /// <summary>How many rebases of this episode the lease refused because the branch moved.</summary>
    public int StaleHeadAttempts { get; private set; }

    /// <summary>Not before this time does the step run again for this episode.</summary>
    public DateTimeOffset? NextAttemptAt { get; private set; }

    /// <summary>When the episode resolved an outcome (or saw the pull request close).</summary>
    public DateTimeOffset? ResolvedAt { get; private set; }

    public bool IsResolved => ResolvedAt is not null;

    public static PendingRebase Start(
        MonitoredRepositoryId repositoryId,
        int issueNumber,
        DateTimeOffset enteredRebasePendingAt) =>
        new()
        {
            MonitoredRepositoryId = repositoryId,
            IssueNumber = issueNumber,
            EnteredRebasePendingAt = enteredRebasePendingAt,
        };

    public bool IsForEpisode(DateTimeOffset enteredRebasePendingAt) =>
        EnteredRebasePendingAt == enteredRebasePendingAt;

    /// <summary>Discards the progress of an earlier episode and starts tracking a new one.</summary>
    public void Restart(DateTimeOffset enteredRebasePendingAt)
    {
        EnteredRebasePendingAt = enteredRebasePendingAt;
        RequestedAt = null;
        TransientFailures = 0;
        StaleHeadAttempts = 0;
        NextAttemptAt = null;
        ResolvedAt = null;
    }

    public bool IsDue(DateTimeOffset now) => NextAttemptAt is not { } next || next <= now;

    /// <summary>Waits <see cref="LostRequestTimeout"/> for the requested rebase's outcome before asking again.</summary>
    public void RecordRequested(DateTimeOffset requestedAt)
    {
        RequestedAt = requestedAt;
        NextAttemptAt = requestedAt + LostRequestTimeout;
    }

    /// <summary>
    /// Records a rebase whose lease push was refused because the branch moved, so the next due pass asks again.
    /// Returns <see langword="true"/> when <paramref name="maxAttempts"/> stale heads are used up.
    /// </summary>
    public bool RecordStaleHead(int maxAttempts)
    {
        StaleHeadAttempts++;
        RequestedAt = null;
        NextAttemptAt = null;
        return StaleHeadAttempts >= maxAttempts;
    }

    /// <summary>
    /// Records a transient failure and backs off exponentially; a request in flight is forgotten, so the next due
    /// pass asks again. Returns <see langword="true"/> when the retry budget is exhausted.
    /// </summary>
    public bool RecordTransientFailure(DateTimeOffset now)
    {
        RequestedAt = null;
        TransientFailures++;
        if (TransientFailures >= MaxTransientFailures)
        {
            return true;
        }

        double factor = Math.Pow(2, TransientFailures - 1);
        TimeSpan backoff = TimeSpan.FromTicks((long)Math.Min(BaseBackoff.Ticks * factor, MaxBackoff.Ticks));
        NextAttemptAt = now + backoff;
        return false;
    }

    public void MarkResolved(DateTimeOffset now)
    {
        ResolvedAt = now;
        NextAttemptAt = null;
    }
}
