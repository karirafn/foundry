using Foundry.Modules.Credentials.Contracts;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Settings.Contracts;
using Foundry.Modules.Settings.Contracts.Queries;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.DispatchPauses;
using Foundry.Modules.Workers.Features.Roles;
using Foundry.Shared;
using Foundry.Shared.Infrastructure;

using DispatchResumedEvent = Foundry.Modules.Workers.Contracts.DispatchResumed;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Workers.Features.Dispatch;

/// <summary>
/// Periodic dispatch loop. Each tick reconciles orphaned runs once (after startup), delegates
/// per-run monitoring to <see cref="WorkerRunMonitor"/>, auto-resumes an expired usage-limit
/// pause, and — when every dispatch gate passes and work waits for a slot — reserves a slot and publishes
/// <see cref="WorkerCapacityAvailable"/>. The role catalog is in-memory and empty until the startup
/// image build publishes it, so the persisted build status alone cannot tell dispatch it is ready.
/// </summary>
internal sealed class WorkerDispatchService(
    IServiceScopeFactory scopeFactory,
    ILogger<WorkerDispatchService> logger,
    TimeProvider timeProvider) : PeriodicBackgroundService(logger)
{
    private const string RoleCatalogNotLoadedMessage = "Dispatch skipped: worker role catalog is not loaded.";
    private const string RoleCatalogLoadedMessage = "Dispatch resumed: worker role catalog is loaded.";

    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(10);

    // Safe without locking — PeriodicTimer loop is single-threaded
    private bool _reconciled;
    private bool _roleCatalogSkipLogged;

    protected override TimeSpan TickInterval => Interval;

    protected override Task TickAsync(CancellationToken cancellationToken)
        => ExecuteTickAsync(cancellationToken);

    internal async Task ExecuteTickAsync(CancellationToken cancellationToken)
    {
        await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();

        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
        // Bridge handlers (WorkerRunFailedBridgeHandler) enqueue integration events inside the
        // TransitionAsync transaction via the outbox interceptor. Using the raw dispatcher means
        // a bridge-handler throw rolls back the entire transaction (state + outbox row) atomically.
        // In production, OutboxIntegrationEventDispatcher only enqueues into a list and never throws,
        // so the bridge handler path is safe without any fault-tolerant wrapper.
        IIntegrationEventDispatcher integrationEventDispatcher =
            scope.ServiceProvider.GetRequiredService<IIntegrationEventDispatcher>();
        IGlobalSettingsQueries settingsQueries =
            scope.ServiceProvider.GetRequiredService<IGlobalSettingsQueries>();
        ICredentialGate credentialGate =
            scope.ServiceProvider.GetRequiredService<ICredentialGate>();
        WorkerRunMonitor runMonitor = scope.ServiceProvider.GetRequiredService<WorkerRunMonitor>();

        List<ActiveRun> activeRuns = await dbContext.Set<ActiveRun>()
            .ToListAsync(cancellationToken);

        int timeoutMinutes = await settingsQueries.GetTimeoutMinutesAsync(cancellationToken);

        if (!_reconciled)
        {
            _reconciled = await runMonitor.ReconcileOrphanedRunsAsync(activeRuns, timeoutMinutes, cancellationToken);
        }

        await runMonitor.MonitorActiveRunsAsync(activeRuns, timeoutMinutes, cancellationToken);

        IDispatchPauseQueries dispatchPauseQueries =
            scope.ServiceProvider.GetRequiredService<IDispatchPauseQueries>();
        DispatchPauseState pauseState = await dispatchPauseQueries.GetDispatchPauseStateAsync(cancellationToken);

        bool autoResumed = await TryAutoResumeAsync(
            dbContext,
            integrationEventDispatcher,
            settingsQueries,
            pauseState,
            cancellationToken);

        bool canDispatch = await credentialGate.CanDispatchAsync(cancellationToken);

        if (!canDispatch)
        {
            logger.LogDebug("Dispatch skipped: credential gate returned false.");
            return;
        }

        if (!autoResumed && (pauseState.IsDispatchPaused || pauseState.UsageLimitResetsAt.HasValue))
        {
            logger.LogDebug(
                "Dispatch skipped: dispatch is paused (IsDispatchPaused={IsDispatchPaused}, UsageLimitResetsAt={UsageLimitResetsAt}).",
                pauseState.IsDispatchPaused,
                pauseState.UsageLimitResetsAt);
            return;
        }

        ImageBuildStatus imageBuildStatus = await settingsQueries.GetImageBuildStatusAsync(cancellationToken);

        if (imageBuildStatus is ImageBuildStatus.Building or ImageBuildStatus.Failed)
        {
            logger.LogDebug(
                "Dispatch skipped: worker image build is not ready (ImageBuildStatus={ImageBuildStatus}).",
                imageBuildStatus);
            return;
        }

        if (scope.ServiceProvider.GetRequiredService<IWorkerRoleCatalogStore>().Current is null)
        {
            LogRoleCatalogNotLoaded();
            return;
        }

        LogRoleCatalogLoadedIfResuming();

        int slotOccupancy = await dbContext.GetSlotOccupancyCountAsync(cancellationToken);
        int maxConcurrent = await settingsQueries.GetMaxConcurrentAsync(cancellationToken);

        if (slotOccupancy >= maxConcurrent)
        {
            logger.LogDebug(
                "Dispatch skipped: {SlotOccupancy}/{MaxConcurrent} slots in use.",
                slotOccupancy,
                maxConcurrent);
            return;
        }

        // One authorization in flight at a time, so a slow outbox cannot pile up reservations (ADR 0069).
        if (await dbContext.Set<DispatchReservation>().AsNoTracking().AnyAsync(cancellationToken))
        {
            logger.LogDebug("Dispatch skipped: a dispatch reservation is still outstanding.");
            return;
        }

        if (!await WorkWaitsForSlotAsync(scope.ServiceProvider, dbContext, settingsQueries, cancellationToken))
        {
            logger.LogDebug("Dispatch skipped: no work waits for a slot.");
            return;
        }

        WorkerRunId workerRunId = WorkerRunId.New();

        // Persist the reservation before dispatching so the slot is durably held as soon as
        // the authorization is published. The reservation and the outbox row are written in
        // one SaveChangesAsync call, making the promise atomic (D5, ADR 0069).
        dbContext.Set<DispatchReservation>().Add(
            DispatchReservation.Reserve(workerRunId, timeProvider.GetUtcNow()));

        await TryDispatchAsync(
            integrationEventDispatcher,
            [new WorkerCapacityAvailable(workerRunId)],
            workerRunId,
            cancellationToken);

        // Harvest: enqueue-before-save ensures WorkerCapacityAvailable is written atomically
        // to outbox_messages alongside the reservation row. Without this save the scoped
        // collector holds the event but it is never drained and the IssueClaimed downstream
        // transition is silently lost.
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    // A cheap over-estimate of what the claim or ClaimSkippedHandler would start: it may let through work the claim then
    // skips, but must never hold back work they would start, so every new kind of work that takes a slot belongs here
    // (ADR 0069). Post-mortems, vettings and audits start only while self-improvement is on.
    private static async Task<bool> WorkWaitsForSlotAsync(
        IServiceProvider services,
        DbContext dbContext,
        IGlobalSettingsQueries settingsQueries,
        CancellationToken cancellationToken)
    {
        if (await services.GetRequiredService<IDispatchQueueQueries>().HasDispatchCandidateAsync(cancellationToken))
        {
            return true;
        }

        if (!await settingsQueries.GetSelfImprovementEnabledAsync(cancellationToken))
        {
            return false;
        }

        return await dbContext.Set<PendingPostmortem>().AsNoTracking().AnyAsync(cancellationToken)
            || await dbContext.Set<PendingVetting>().AsNoTracking().AnyAsync(p => p.WorkerRunId == null, cancellationToken)
            || await dbContext.Set<PendingRetrospective>().AsNoTracking().AnyAsync(cancellationToken);
    }

    /// <summary>
    /// Exposed as <c>internal</c> for unit tests that need to verify the reachability signal
    /// returned by <see cref="WorkerRunMonitor.ReconcileOrphanedRunsAsync"/>.
    /// </summary>
    internal async Task<bool> ReconcileOrphanedRunsForTestAsync(CancellationToken cancellationToken)
    {
        await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();

        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
        IGlobalSettingsQueries settingsQueries =
            scope.ServiceProvider.GetRequiredService<IGlobalSettingsQueries>();
        WorkerRunMonitor runMonitor = scope.ServiceProvider.GetRequiredService<WorkerRunMonitor>();

        List<ActiveRun> activeRuns = await dbContext.Set<ActiveRun>()
            .ToListAsync(cancellationToken);

        int timeoutMinutes = await settingsQueries.GetTimeoutMinutesAsync(cancellationToken);

        return await runMonitor.ReconcileOrphanedRunsAsync(activeRuns, timeoutMinutes, cancellationToken);
    }

    /// <summary>
    /// When the usage-limit reset time has passed and auto-resume is enabled, calls
    /// <see cref="DispatchPause.ClearUsageLimitPause"/>, persists, and publishes
    /// <see cref="DispatchResumedEvent"/> only when no manual pause remains.
    /// Returns <c>true</c> when dispatch is now fully unpaused (safe for the caller to
    /// bypass the stale pause-state gate), <c>false</c> when a manual pause still holds.
    /// </summary>
    private async Task<bool> TryAutoResumeAsync(
        DbContext dbContext,
        IIntegrationEventDispatcher integrationEventDispatcher,
        IGlobalSettingsQueries settingsQueries,
        DispatchPauseState pauseState,
        CancellationToken cancellationToken)
    {
        if (!pauseState.UsageLimitResetsAt.HasValue ||
            pauseState.UsageLimitResetsAt.Value > DateTimeOffset.UtcNow ||
            !await settingsQueries.GetAutoResumeOnUsageResetAsync(cancellationToken))
        {
            return false;
        }

        DispatchPause? pause = await dbContext.FindDispatchPauseAsync(cancellationToken);

        if (pause is null)
        {
            return false;
        }

        bool fullyUnpaused = pause.ClearUsageLimitPause();

        if (fullyUnpaused)
        {
            // Enqueue before save so the outbox interceptor harvests DispatchResumed atomically
            // with the pause change. DispatchResumed has a durable consumer (DispatchResumedHandler
            // in Issues re-queues failed issues), so it must go through the outbox.
            await integrationEventDispatcher.DispatchAsync([new DispatchResumedEvent()], cancellationToken);
        }
        // When a manual pause remains, suppress DispatchResumed — the operator has explicitly
        // halted dispatch and the event would falsely signal that dispatch has resumed.

        await dbContext.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "Usage limit reset time has passed; usage-limit pause cleared (was paused until {ResetsAt}). "
            + "Dispatch fully unpaused: {FullyUnpaused}.",
            pauseState.UsageLimitResetsAt.Value,
            fullyUnpaused);

        return fullyUnpaused;
    }

    private void LogRoleCatalogNotLoaded()
    {
        // Information on the transition, not every tick: operators and the composed-host smoke test
        // wait on the first line, and repeating it every interval floods the log during a long outage.
        if (_roleCatalogSkipLogged)
        {
            logger.LogDebug(RoleCatalogNotLoadedMessage);
            return;
        }

        logger.LogInformation(RoleCatalogNotLoadedMessage);
        _roleCatalogSkipLogged = true;
    }

    private void LogRoleCatalogLoadedIfResuming()
    {
        if (!_roleCatalogSkipLogged)
        {
            return;
        }

        logger.LogInformation(RoleCatalogLoadedMessage);
        _roleCatalogSkipLogged = false;
    }

    private async Task TryDispatchAsync(
        IIntegrationEventDispatcher integrationEventDispatcher,
        IEnumerable<IIntegrationEvent> events,
        WorkerRunId workerRunId,
        CancellationToken cancellationToken)
    {
        try
        {
            await integrationEventDispatcher.DispatchAsync(events, cancellationToken);
        }
#pragma warning disable CA1031 // Any failure in the handler (e.g. DB error during issue transition) must not crash the BackgroundService tick; the stuck state is visible via the warning log.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            logger.LogWarning(ex, "Failed to dispatch integration event for WorkerRun {WorkerRunId}", workerRunId);
        }
    }
}
