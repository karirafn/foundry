using Foundry.Modules.Improvement.Domain.Audits;
using Foundry.Modules.Improvement.Domain.Schedule;

using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Improvement.Features.Retrospectives;

internal static class AuditHistory
{
    /// <summary>
    /// The start of the latest audit of any result, running, completed or failed; <see langword="null"/> before the
    /// first audit.
    /// </summary>
    public static async Task<DateTimeOffset?> LatestStartedAtAsync(this DbContext dbContext, CancellationToken cancellationToken)
    {
        // Audits are few, so the latest start is picked here rather than ordering by the stored text.
        List<DateTimeOffset> startTimes = await dbContext.Set<Audit>()
            .Select(a => a.StartedAt)
            .ToListAsync(cancellationToken);
        return startTimes.Count == 0 ? null : startTimes.Max();
    }

    /// <summary>The latest audit by start, of any result; <see langword="null"/> before the first audit.</summary>
    public static async Task<Audit?> LatestAuditAsync(this DbContext dbContext, CancellationToken cancellationToken)
    {
        // Audits are few, so the latest is picked here rather than ordering by the stored text.
        List<Audit> audits = await dbContext.Set<Audit>()
            .AsNoTracking()
            .ToListAsync(cancellationToken);
        return audits.MaxBy(a => a.StartedAt);
    }

    public static Task<bool> IsAuditRunningAsync(this DbContext dbContext, CancellationToken cancellationToken) =>
        dbContext.Set<Audit>().AnyAsync(a => a.EndedAt == null, cancellationToken);

    /// <summary>The schedule's one row, added to the context when it is not stored yet.</summary>
    public static async Task<RetrospectiveSchedule> ScheduleAsync(this DbContext dbContext, CancellationToken cancellationToken)
    {
        RetrospectiveSchedule? schedule = await dbContext.Set<RetrospectiveSchedule>()
            .SingleOrDefaultAsync(s => s.Id == RetrospectiveSchedule.SingletonId, cancellationToken);

        if (schedule is not null)
        {
            return schedule;
        }

        schedule = RetrospectiveSchedule.Create();
        dbContext.Set<RetrospectiveSchedule>().Add(schedule);
        return schedule;
    }
}
