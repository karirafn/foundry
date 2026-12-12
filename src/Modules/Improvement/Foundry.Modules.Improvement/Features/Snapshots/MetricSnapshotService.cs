using Foundry.Shared.Infrastructure;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Improvement.Features.Snapshots;

/// <summary>
/// On its first tick, a minute after startup, and then every <see cref="RunInterval"/>, fills every missing Metric Snapshot and records the
/// point-in-time entries. Foundry runs only during working hours, so nothing waits for a fixed time of day: a bucket
/// that ended while Foundry was off is filled at the next startup.
/// </summary>
internal sealed class MetricSnapshotService : PeriodicBackgroundService
{
    internal static readonly TimeSpan RunInterval = TimeSpan.FromHours(1);

    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<MetricSnapshotService> _log;
    private DateTimeOffset? _lastRunAt;

    // Explicit constructor required — PeriodicBackgroundService has a protected constructor,
    // so primary constructors are not available here.
    public MetricSnapshotService(
        IServiceScopeFactory scopeFactory,
        TimeProvider timeProvider,
        ILogger<MetricSnapshotService> logger) : base(logger)
    {
        _scopeFactory = scopeFactory;
        _timeProvider = timeProvider;
        _log = logger;
    }

    protected override TimeSpan TickInterval => Interval;

    protected override string ServiceName => nameof(MetricSnapshotService);

    /// <summary>
    /// Exposes <see cref="TickAsync"/> for direct invocation in unit tests without
    /// spinning up the full <see cref="PeriodicBackgroundService.ExecuteAsync"/> loop.
    /// </summary>
    internal Task TickForTest(CancellationToken cancellationToken) => TickAsync(cancellationToken);

    protected override async Task TickAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset now = _timeProvider.GetUtcNow();

        if (_lastRunAt is { } last && now - last < RunInterval)
        {
            return;
        }

        // Set before the run, so a run that throws is retried an hour later rather than every minute.
        _lastRunAt = now;

        await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
        MetricSnapshotFiller filler = scope.ServiceProvider.GetRequiredService<MetricSnapshotFiller>();

        int filled = await filler.FillMissingAsync(now, cancellationToken);
        await filler.ObserveAsync(now, cancellationToken);

        if (filled > 0)
        {
            _log.LogInformation("Stored the metric snapshots of {Count} finished bucket(s).", filled);
        }
    }
}
