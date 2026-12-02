namespace Foundry.Modules.Improvement.Domain.Schedule;

/// <summary>
/// The scheduled retrospective's due state, one row for all of Foundry: since when an audit has been due, and how much
/// Foundry running time it has waited for a quiet dispatch queue. It is kept across restarts, so time while Foundry is
/// stopped neither counts nor loses what was waited before.
/// </summary>
internal sealed class RetrospectiveSchedule
{
    internal const int SingletonId = 1;

    // Private parameterless constructor for EF Core materialization.
    private RetrospectiveSchedule()
    {
    }

    public int Id { get; private set; }

    /// <summary>When the audit became due; <see langword="null"/> while none is due.</summary>
    public DateTimeOffset? DueSince { get; private set; }

    /// <summary>The Foundry running time the due audit has waited for a quiet queue.</summary>
    public TimeSpan DueRunningTime { get; private set; }

    public bool QuietWaitExpired => DueRunningTime >= RetrospectiveScheduleRules.QuietWaitLimit;

    public static RetrospectiveSchedule Create() => new() { Id = SingletonId };

    /// <summary>Records that an audit is due; keeps the first due time while it stays due.</summary>
    public void MarkDue(DateTimeOffset now) => DueSince ??= now;

    /// <summary>Adds running time the due audit waited; nothing is added while none is due or for a clock that went back.</summary>
    public void AddWaitedTime(TimeSpan elapsed)
    {
        if (DueSince is null || elapsed <= TimeSpan.Zero)
        {
            return;
        }

        DueRunningTime += elapsed;
    }

    /// <summary>Clears the due state, when an audit opens or none is due.</summary>
    public void Reset()
    {
        DueSince = null;
        DueRunningTime = TimeSpan.Zero;
    }
}
