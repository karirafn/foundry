namespace Foundry.Modules.Improvement.Domain.Schedule;

/// <summary>When the scheduled retrospective is due and how long it waits for a quiet dispatch queue, kept in one place.</summary>
internal static class RetrospectiveScheduleRules
{
    /// <summary>An audit is due once the previous one started this long ago.</summary>
    public static readonly TimeSpan AuditAge = TimeSpan.FromDays(7);

    /// <summary>An audit is due only once this many issues finished since the previous one started.</summary>
    public const int MinimumFinishedIssues = 20;

    /// <summary>A due audit starts anyway once it has waited this much Foundry running time for a quiet queue.</summary>
    public static readonly TimeSpan QuietWaitLimit = TimeSpan.FromHours(24);

    /// <summary>How often the scheduler decides whether an audit is due.</summary>
    public static readonly TimeSpan TickInterval = TimeSpan.FromMinutes(15);

    /// <summary>
    /// Whether an audit is due: enough issues finished since <paramref name="lastAuditAt"/>, and either no audit has run
    /// or the last one started at least <see cref="AuditAge"/> before <paramref name="now"/>.
    /// </summary>
    public static bool IsDue(DateTimeOffset? lastAuditAt, int issuesFinishedSince, DateTimeOffset now) =>
        issuesFinishedSince >= MinimumFinishedIssues
        && (lastAuditAt is not { } last || now - last >= AuditAge);

    /// <summary>When the age check next passes; <see langword="null"/> when no audit has run, so the age never holds one back.</summary>
    public static DateTimeOffset? NextDueAt(DateTimeOffset? lastAuditAt) => lastAuditAt + AuditAge;
}
