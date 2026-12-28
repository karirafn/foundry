using System.Threading.Channels;

using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Modules.Settings.Contracts;
using Foundry.Modules.Settings.Contracts.Queries;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Features.DockerAvailability;
using Foundry.Modules.Workers.Features.Publishing;
using Foundry.Modules.Workers.Features.Roles;
using Foundry.Shared.Infrastructure;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Workers.Features.Checks;

/// <summary>
/// Runs queued <see cref="ChecksRun"/>s one at a time across all repositories, oldest request first, outside the
/// Worker Slots (ADR 0146). It wakes on a request, when a run ends, or every <see cref="Interval"/>, and reads the rows
/// each time. While Docker is unavailable or no worker image is ready, nothing launches; a run whose repository is on a
/// paused provider host (ADR 0087) waits. A Claude usage pause never holds a run. A row still running when no run is in
/// flight was interrupted by a restart: it is queued again, and every checks container and Checks Run volume is removed
/// before the next launch.
/// </summary>
internal sealed class ChecksRunDispatcher : PeriodicBackgroundService
{
    internal static readonly TimeSpan Interval = TimeSpan.FromSeconds(10);

    // Capacity 1 with DropWrite collapses repeated requests into one wake: each wake reads every queued row.
    private readonly Channel<bool> _wake = Channel.CreateBounded<bool>(
        new BoundedChannelOptions(capacity: 1)
        {
            FullMode = BoundedChannelFullMode.DropWrite,
            SingleReader = true,
            SingleWriter = false,
        });

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IDockerAvailabilityState _dockerAvailability;
    private readonly ILogger<ChecksRunDispatcher> _log;
    private readonly Lock _lock = new();
    private Task _inFlight = Task.CompletedTask;
    private bool _running;

    // Explicit constructor required — PeriodicBackgroundService has a protected constructor,
    // so primary constructors are not available here.
    public ChecksRunDispatcher(
        IServiceScopeFactory scopeFactory,
        IDockerAvailabilityState dockerAvailability,
        ILogger<ChecksRunDispatcher> logger) : base(logger)
    {
        _scopeFactory = scopeFactory;
        _dockerAvailability = dockerAvailability;
        _log = logger;
    }

    protected override TimeSpan TickInterval => Interval;

    protected override string ServiceName => nameof(ChecksRunDispatcher);

    /// <summary>Asks for a pass now, once a request is recorded.</summary>
    public void Wake() => _wake.Writer.TryWrite(true);

    /// <summary>Runs one pass and waits for the run it launched, so tests observe the finished run.</summary>
    internal async Task TickForTest(CancellationToken cancellationToken)
    {
        await TickAsync(cancellationToken);
        await InFlight;
    }

    private bool IsRunning
    {
        get
        {
            lock (_lock)
            {
                return _running;
            }
        }
    }

    private Task InFlight
    {
        get
        {
            lock (_lock)
            {
                return _inFlight;
            }
        }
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
            // The stopping token cancels the in-flight run; its row stays running and is queued again at startup.
            await InFlight;
        }
    }

    protected override async Task TickAsync(CancellationToken cancellationToken)
    {
        if (!_dockerAvailability.IsAvailable || IsRunning)
        {
            return;
        }

        await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
        IServiceProvider services = scope.ServiceProvider;
        DbContext dbContext = services.GetRequiredService<DbContext>();

        await RequeueInterruptedAsync(dbContext, cancellationToken);

        if (!await IsWorkerImageReadyAsync(
            services.GetRequiredService<IGlobalSettingsQueries>(),
            services.GetRequiredService<IWorkerRoleCatalogStore>(),
            cancellationToken))
        {
            return;
        }

        List<ChecksRun> queued = await dbContext.Set<ChecksRun>()
            .AsNoTracking()
            .Where(r => r.Status == ChecksRunStatus.Queued)
            .ToListAsync(cancellationToken);

        if (queued.Count == 0)
        {
            return;
        }

        PublishGate hostGate = await PublishGate.ReadAsync(
            services.GetRequiredService<IDispatchPauseQueries>(),
            services.GetRequiredService<IRepositoryDispatchQueries>(),
            cancellationToken);

        foreach (ChecksRun run in queued.OrderBy(r => r.RequestedAt))
        {
            if (await hostGate.IsHostPausedAsync(run.RepositoryId, cancellationToken))
            {
                continue;
            }

            Launch(run, cancellationToken);
            return;
        }
    }

    private async Task RequeueInterruptedAsync(DbContext dbContext, CancellationToken cancellationToken)
    {
        List<ChecksRun> running = await dbContext.Set<ChecksRun>()
            .Where(r => r.Status == ChecksRunStatus.Running)
            .ToListAsync(cancellationToken);

        foreach (ChecksRun run in running)
        {
            run.Interrupt();
        }

        if (running.Count == 0)
        {
            return;
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        _log.LogInformation("Queued {Count} interrupted checks run(s) again.", running.Count);
    }

    // The same gate slot dispatch reads: a building or failed image, or no role catalog yet, launches nothing.
    internal static async Task<bool> IsWorkerImageReadyAsync(
        IGlobalSettingsQueries globalSettingsQueries,
        IWorkerRoleCatalogStore roleCatalogStore,
        CancellationToken cancellationToken)
    {
        ImageBuildStatus status = await globalSettingsQueries.GetImageBuildStatusAsync(cancellationToken);

        return status is not (ImageBuildStatus.Building or ImageBuildStatus.Failed)
            && roleCatalogStore.Current is not null;
    }

    private void Launch(ChecksRun run, CancellationToken stoppingToken)
    {
        lock (_lock)
        {
            _running = true;
            _inFlight = Task.Run(() => RunOneAsync(run, stoppingToken), CancellationToken.None);
        }
    }

    private async Task RunOneAsync(ChecksRun run, CancellationToken stoppingToken)
    {
        try
        {
            await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();

            // Only one run is ever in flight, so any checks container or Checks Run volume now is a leftover.
            await scope.ServiceProvider.GetRequiredService<IChecksContainer>().RemoveLeftoversAsync(stoppingToken);
            await scope.ServiceProvider.GetRequiredService<ChecksRunExecution>().RunAsync(run.Id, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Host stopping: the row stays running and is queued again at startup.
        }
#pragma warning disable CA1031 // One run's failure must not stop the dispatcher; its row is queued again on the next pass.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _log.LogWarning(
                ex,
                "Checks run {ChecksRunId} of {HeadCommit} for issue #{IssueNumber} threw; it is queued again on the next pass.",
                run.Id.Value,
                run.HeadCommit.Value,
                run.IssueNumber);
        }
        finally
        {
            lock (_lock)
            {
                _running = false;
            }

            // The next queued run, or this one re-queued for its retry, starts without waiting for the heartbeat.
            Wake();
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
            // The heartbeat elapsed: tick anyway, so a run held by a pause, Docker or the image runs once it clears.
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
#pragma warning disable CA1031 // A pass failure must not stop the dispatcher; the next wake reads the rows again.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _log.LogError(ex, "Unhandled exception in {ServiceName} tick.", ServiceName);
        }
    }
}
