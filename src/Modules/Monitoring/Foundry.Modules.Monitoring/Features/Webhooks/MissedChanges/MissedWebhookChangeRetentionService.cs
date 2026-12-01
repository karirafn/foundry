using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Shared.Infrastructure;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Monitoring.Features.Webhooks.MissedChanges;

/// <summary>
/// Deletes recorded Missed Changes older than <see cref="RetentionPeriod"/>, measured from detection, in batches of
/// <see cref="DeleteBatchSize"/>.
/// </summary>
internal sealed class MissedWebhookChangeRetentionService : PeriodicBackgroundService
{
    internal const int DeleteBatchSize = 200;

    internal static readonly TimeSpan RetentionPeriod = TimeSpan.FromDays(90);

    internal static readonly TimeSpan SweepInterval = TimeSpan.FromHours(1);

    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<MissedWebhookChangeRetentionService> _log;
    private DateTimeOffset? _lastCompletedSweepAt;

    // Explicit constructor required — PeriodicBackgroundService has a protected constructor,
    // so primary constructors are not available here.
    public MissedWebhookChangeRetentionService(
        IServiceScopeFactory scopeFactory,
        TimeProvider timeProvider,
        ILogger<MissedWebhookChangeRetentionService> logger) : base(logger)
    {
        _scopeFactory = scopeFactory;
        _timeProvider = timeProvider;
        _log = logger;
    }

    protected override TimeSpan TickInterval => Interval;

    protected override string ServiceName => nameof(MissedWebhookChangeRetentionService);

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
        int deleted = await db.Set<MissedWebhookChange>()
            .Where(c => c.DetectedAt < cutoff)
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
                "Missed webhook change retention sweep deleted {Count} row(s) detected before {Cutoff:O}.",
                deleted,
                cutoff);
        }
    }
}
