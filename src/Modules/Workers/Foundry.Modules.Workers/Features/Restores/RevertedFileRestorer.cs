using System.Threading.Channels;

using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Features.DockerAvailability;
using Foundry.Modules.Workers.Features.Publishing;
using Foundry.Shared.Infrastructure;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Workers.Features.Restores;

/// <summary>
/// Runs each <see cref="PendingRestore"/> through the Publisher's restore mode off the monitoring loop, concurrently, each
/// in its own scope. It wakes on a request or every <see cref="Interval"/> and reads the pending rows each time, so a
/// request a restart interrupted runs again. While Docker is unavailable, or a request's repository is on a paused
/// provider host (ADR 0087), the request stays pending and nothing fails.
/// </summary>
internal sealed class RevertedFileRestorer : PeriodicBackgroundService
{
    internal static readonly TimeSpan Interval = TimeSpan.FromSeconds(10);

    // Capacity 1 with DropWrite collapses repeated requests into one wake: each wake reads every pending row.
    private readonly Channel<bool> _wake = Channel.CreateBounded<bool>(
        new BoundedChannelOptions(capacity: 1)
        {
            FullMode = BoundedChannelFullMode.DropWrite,
            SingleReader = true,
            SingleWriter = false,
        });

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IDockerAvailabilityState _dockerAvailability;
    private readonly ILogger<RevertedFileRestorer> _log;
    private readonly Lock _lock = new();
    private readonly HashSet<RevertedFileRestoreId> _running = [];
    private readonly HashSet<Task> _inFlight = [];

    // Explicit constructor required — PeriodicBackgroundService has a protected constructor,
    // so primary constructors are not available here.
    public RevertedFileRestorer(
        IServiceScopeFactory scopeFactory,
        IDockerAvailabilityState dockerAvailability,
        ILogger<RevertedFileRestorer> logger) : base(logger)
    {
        _scopeFactory = scopeFactory;
        _dockerAvailability = dockerAvailability;
        _log = logger;
    }

    protected override TimeSpan TickInterval => Interval;

    protected override string ServiceName => nameof(RevertedFileRestorer);

    /// <summary>Asks for a pass now, once a request is recorded.</summary>
    public void Wake() => _wake.Writer.TryWrite(true);

    /// <summary>Runs one pass and waits for every restore it launched, so tests observe the finished restores.</summary>
    internal async Task TickForTest(CancellationToken cancellationToken)
    {
        await TickAsync(cancellationToken);
        await WhenInFlightCompleteAsync();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await WaitForWakeAsync(stoppingToken);

                while (_wake.Reader.TryRead(out bool _))
                {
                }

                await RunGuardedTickAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Clean shutdown.
        }
        finally
        {
            // The stopping token cancels the in-flight restores; their rows stay pending and run again at startup.
            await WhenInFlightCompleteAsync();
        }
    }

    protected override async Task TickAsync(CancellationToken cancellationToken)
    {
        if (!_dockerAvailability.IsAvailable)
        {
            return;
        }

        await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
        List<PendingRestore> pending = await dbContext.Set<PendingRestore>()
            .AsNoTracking()
            .Where(p => p.Status == PendingRestoreStatus.Pending)
            .ToListAsync(cancellationToken);

        lock (_lock)
        {
            pending.RemoveAll(restore => _running.Contains(restore.Id));
        }

        if (pending.Count == 0)
        {
            return;
        }

        PublishGate hostGate = await PublishGate.ReadAsync(
            scope.ServiceProvider.GetRequiredService<IDispatchPauseQueries>(),
            scope.ServiceProvider.GetRequiredService<IRepositoryDispatchQueries>(),
            cancellationToken);

        foreach (PendingRestore restore in pending.OrderBy(p => p.RequestedAt))
        {
            if (await hostGate.IsHostPausedAsync(restore.RepositoryId, cancellationToken))
            {
                continue;
            }

            lock (_lock)
            {
                if (!_running.Add(restore.Id))
                {
                    continue;
                }
            }

            Launch(restore, cancellationToken);
        }
    }

    private void Launch(PendingRestore restore, CancellationToken stoppingToken)
    {
        Task run = Task.Run(() => RestoreOneAsync(restore, stoppingToken), CancellationToken.None);

        lock (_lock)
        {
            _inFlight.Add(run);
        }

        _ = run.ContinueWith(
            completed =>
            {
                lock (_lock)
                {
                    _inFlight.Remove(completed);
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private async Task RestoreOneAsync(PendingRestore restore, CancellationToken stoppingToken)
    {
        try
        {
            await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
            RevertedFileRestore run = scope.ServiceProvider.GetRequiredService<RevertedFileRestore>();
            await run.RunAsync(restore.Id, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Host stopping: the row stays pending and runs again at startup.
        }
#pragma warning disable CA1031 // One restore's failure must not stop the others; its row stays pending for the next pass.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _log.LogWarning(
                ex,
                "Restoring reverted files on {Branch} for issue #{IssueNumber} threw; the request stays pending for the next pass.",
                restore.Branch.Value,
                restore.IssueNumber);
        }
        finally
        {
            lock (_lock)
            {
                _running.Remove(restore.Id);
            }
        }
    }

    private async Task WaitForWakeAsync(CancellationToken stoppingToken)
    {
        using CancellationTokenSource heartbeat = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        heartbeat.CancelAfter(Interval);

        try
        {
            await _wake.Reader.WaitToReadAsync(heartbeat.Token);
        }
        catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
        {
            // The heartbeat elapsed: tick anyway, so a request held by a pause or Docker outage runs once it clears.
        }
    }

    private async Task RunGuardedTickAsync(CancellationToken stoppingToken)
    {
        try
        {
            await TickAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // A pass failure must not stop the restorer; the next wake reads the pending rows again.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _log.LogError(ex, "Unhandled exception in {ServiceName} tick.", ServiceName);
        }
    }

    private Task WhenInFlightCompleteAsync()
    {
        Task[] inFlight;
        lock (_lock)
        {
            inFlight = [.. _inFlight];
        }

        // RestoreOneAsync handles its own failures, so these tasks never fault.
        return Task.WhenAll(inFlight);
    }
}
