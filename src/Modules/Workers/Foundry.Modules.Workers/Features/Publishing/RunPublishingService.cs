using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Shared.Infrastructure;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Workers.Features.Publishing;

/// <summary>
/// The publishing loop (ADR 0100): discards unpublished runs (failed or blocked) past their Hand-off time to live, starts due publish
/// retries, and publishes every publishing run. A separate loop from dispatch, so a slow push never delays monitoring.
/// A run whose repository cannot publish (its provider host paused, or a Publish Hold Monitoring reports) waits,
/// spending no attempt, and is retried on the first tick the hold has cleared; the hold never extends its Hand-off time
/// to live, because the discard check runs first.
/// </summary>
internal sealed class RunPublishingService(
    IServiceScopeFactory scopeFactory,
    ILogger<RunPublishingService> logger,
    TimeProvider timeProvider) : PeriodicBackgroundService(logger)
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(10);

    protected override TimeSpan TickInterval => Interval;

    protected override Task TickAsync(CancellationToken cancellationToken) => ExecuteTickAsync(cancellationToken);

    internal async Task ExecuteTickAsync(CancellationToken cancellationToken)
    {
        await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
        WorkerRunPublisher runPublisher = scope.ServiceProvider.GetRequiredService<WorkerRunPublisher>();
        PublishGate gate = await PublishGate.ReadAsync(
            scope.ServiceProvider.GetRequiredService<IDispatchPauseQueries>(),
            scope.ServiceProvider.GetRequiredService<IRepositoryDispatchQueries>(),
            cancellationToken);
        DateTimeOffset now = timeProvider.GetUtcNow();

        // Filtered in memory: SQLite cannot translate DateTimeOffset comparisons.
        List<PublishBlockedRun> blockedRuns = await dbContext.Set<PublishBlockedRun>().ToListAsync(cancellationToken);

        foreach (PublishBlockedRun blocked in blockedRuns.Where(blocked => blocked.DiscardsAt <= now))
        {
            await runPublisher.DiscardAsync(blocked, cancellationToken);
        }

        List<PublishFailedRun> failedRuns = await dbContext.Set<PublishFailedRun>().ToListAsync(cancellationToken);

        foreach (PublishFailedRun failed in failedRuns)
        {
            if (failed.DiscardsAt <= now)
            {
                await runPublisher.DiscardAsync(failed, cancellationToken);
            }
            else if (failed.IsRetryDue(now))
            {
                await RetryUnlessHeldAsync(failed, gate, runPublisher, cancellationToken);
            }
        }

        List<PublishingRun> publishingRuns = await dbContext.Set<PublishingRun>().ToListAsync(cancellationToken);

        foreach (PublishingRun run in publishingRuns)
        {
            if (await gate.HeldByAsync(run.MonitoredRepositoryId, cancellationToken) is { } cause)
            {
                await runPublisher.HoldAsync(run, cause, cancellationToken);
            }
            else
            {
                await runPublisher.PublishAsync(run, cancellationToken);
            }
        }
    }

    private static async Task RetryUnlessHeldAsync(
        PublishFailedRun failed,
        PublishGate gate,
        WorkerRunPublisher runPublisher,
        CancellationToken cancellationToken)
    {
        if (await gate.HeldByAsync(failed.MonitoredRepositoryId, cancellationToken) is { } cause)
        {
            await runPublisher.HoldAsync(failed, cause, cancellationToken);
            return;
        }

        await runPublisher.RetryAsync(failed, cancellationToken);
    }
}
