using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Shared.Infrastructure;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Workers.Features.DispatchPauses;

/// <summary>
/// Deletes closed Dispatch Pause Intervals that ended more than <see cref="RetentionPeriod"/> ago, in batches of
/// <see cref="DeleteBatchSize"/>. An open interval is never deleted, however long ago it started.
/// </summary>
internal sealed class DispatchPauseIntervalRetentionService : PeriodicBackgroundService
{
    internal const int DeleteBatchSize = 200;

    internal static readonly TimeSpan RetentionPeriod = TimeSpan.FromDays(180);

    internal static readonly TimeSpan SweepInterval = TimeSpan.FromHours(1);

    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<DispatchPauseIntervalRetentionService> _log;
    private DateTimeOffset? _lastCompletedSweepAt;

    // Explicit constructor required — PeriodicBackgroundService has a protected constructor,
    // so primary constructors are not available here.
    public DispatchPauseIntervalRetentionService(
        IServiceScopeFactory scopeFactory,
        TimeProvider timeProvider,
        ILogger<DispatchPauseIntervalRetentionService> logger) : base(logger)
    {
        _scopeFactory = scopeFactory;
        _timeProvider = timeProvider;
        _log = logger;
    }

    protected override TimeSpan TickInterval => Interval;

    protected override string ServiceName => nameof(DispatchPauseIntervalRetentionService);

    /// <summary>
    /// Exposes <see cref="TickAsync"/> for direct invocation in unit tests without
    /// spinning up the full <see cref="PeriodicBackgroundService.ExecuteAsync"/> loop.
    /// </summary>
    internal Task TickForTest(CancellationToken cancellationToken) => TickAsync(cancellationToken);

    protected override async Task TickAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset now = _timeProvider.GetUtcNow();

        if (_lastCompletedSweepAt is { } last && now - last < SweepInterval)
        {
            return;
        }

        await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
        DbContext db = scope.ServiceProvider.GetRequiredService<DbContext>();

        DateTimeOffset cutoff = now - RetentionPeriod;

        // No OrderBy: every matching row is past retention, so any batch is correct.
        int deleted = await db.Set<DispatchPauseInterval>()
            .Where(i => i.EndedAt != null && i.EndedAt < cutoff)
            .Take(DeleteBatchSize)
            .ExecuteDeleteAsync(cancellationToken);

        // A full batch may leave more expired rows, so the throttle stays open and the next tick
        // sweeps again; an underfull batch drained the backlog and restores the throttled cadence.
        if (deleted < DeleteBatchSize)
        {
            _lastCompletedSweepAt = now;
        }

        if (deleted > 0)
        {
            _log.LogInformation(
                "Dispatch pause interval retention sweep deleted {Count} interval(s) that ended before {Cutoff:O}.",
                deleted,
                cutoff);
        }
    }
}
