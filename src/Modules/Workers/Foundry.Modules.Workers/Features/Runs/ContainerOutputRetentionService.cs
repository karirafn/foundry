using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared.Infrastructure;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Workers.Features.Runs;

/// <summary>
/// Clears the Container Output of completed and failed runs that ended more than
/// <see cref="RetentionPeriod"/> ago, in batches of <see cref="ClearBatchSize"/>. Runs in any other
/// state keep their output, because the publisher still reads it.
/// </summary>
internal sealed class ContainerOutputRetentionService : PeriodicBackgroundService
{
    internal const int ClearBatchSize = 200;

    internal static readonly TimeSpan RetentionPeriod = TimeSpan.FromDays(7);

    internal static readonly TimeSpan SweepInterval = TimeSpan.FromHours(1);

    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ContainerOutputRetentionService> _log;
    private DateTimeOffset? _lastCompletedSweepAt;

    // Explicit constructor required — PeriodicBackgroundService has a protected constructor,
    // so primary constructors are not available here.
    public ContainerOutputRetentionService(
        IServiceScopeFactory scopeFactory,
        TimeProvider timeProvider,
        ILogger<ContainerOutputRetentionService> logger) : base(logger)
    {
        _scopeFactory = scopeFactory;
        _timeProvider = timeProvider;
        _log = logger;
    }

    protected override TimeSpan TickInterval => Interval;

    protected override string ServiceName => nameof(ContainerOutputRetentionService);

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

        // The end times have no SQL-comparable column type on SQLite, so the due runs are picked in memory.
        List<EndedRun> completed = await db.Set<CompletedRun>()
            .Where(r => r.ContainerOutput != null)
            .Select(r => new EndedRun(r.Id, r.CompletedAt))
            .ToListAsync(cancellationToken);
        List<EndedRun> failed = await db.Set<FailedRun>()
            .Where(r => r.ContainerOutput != null)
            .Select(r => new EndedRun(r.Id, r.FailedAt))
            .ToListAsync(cancellationToken);

        List<WorkerRunId> due = [.. completed.Concat(failed)
            .Where(r => r.EndedAt < cutoff)
            .Take(ClearBatchSize)
            .Select(r => r.Id)];

        int cleared = 0;
        if (due.Count > 0)
        {
            cleared += await db.Set<CompletedRun>()
                .Where(r => due.Contains(r.Id))
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.ContainerOutput, (string?)null), cancellationToken);
            cleared += await db.Set<FailedRun>()
                .Where(r => due.Contains(r.Id))
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.ContainerOutput, (string?)null), cancellationToken);
        }

        // A full batch may leave more due runs, so the throttle stays open and the next tick
        // sweeps again; an underfull batch drained the backlog and restores the throttled cadence.
        if (due.Count < ClearBatchSize)
        {
            _lastCompletedSweepAt = now;
        }

        if (cleared > 0)
        {
            _log.LogInformation(
                "Container output retention sweep cleared {Count} run(s) ended before {Cutoff:O}.",
                cleared,
                cutoff);
        }
    }

    private sealed record EndedRun(WorkerRunId Id, DateTimeOffset EndedAt);
}
