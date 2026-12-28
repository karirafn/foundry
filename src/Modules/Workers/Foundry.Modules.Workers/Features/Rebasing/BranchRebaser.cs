using System.Threading.Channels;

using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Modules.Workers.Contracts.Commands;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Modules.Workers.Features.DockerAvailability;
using Foundry.Modules.Workers.Features.Publishing;
using Foundry.Shared;
using Foundry.Shared.Infrastructure;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Workers.Features.Rebasing;

/// <summary>
/// The Branch Rebaser: accepts rebase and conflict-check requests into an in-memory queue and runs each through the
/// Publisher's rebase mode off the caller's loop, concurrently, each in its own scope. It wakes on a request or every
/// <see cref="Interval"/>. A request whose repository is on a paused provider host, or any request while Docker is
/// unavailable, stays queued and raises nothing, so an outage costs the caller none of its retry budget.
/// </summary>
internal sealed class BranchRebaser : PeriodicBackgroundService, IBranchRebaser
{
    internal static readonly TimeSpan Interval = TimeSpan.FromSeconds(10);

    // Capacity 1 with DropWrite collapses repeated requests into one wake: each wake reads the whole queue.
    private readonly Channel<bool> _wake = Channel.CreateBounded<bool>(
        new BoundedChannelOptions(capacity: 1)
        {
            FullMode = BoundedChannelFullMode.DropWrite,
            SingleReader = true,
            SingleWriter = false,
        });

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IDockerAvailabilityState _dockerAvailability;
    private readonly ILogger<BranchRebaser> _log;
    private readonly Lock _lock = new();
    private readonly List<BranchRebaseRequest> _queued = [];
    private readonly HashSet<BranchRebaseKey> _running = [];
    private readonly HashSet<Task> _inFlight = [];

    // Explicit constructor required — PeriodicBackgroundService has a protected constructor,
    // so primary constructors are not available here.
    public BranchRebaser(
        IServiceScopeFactory scopeFactory,
        IDockerAvailabilityState dockerAvailability,
        ILogger<BranchRebaser> logger) : base(logger)
    {
        _scopeFactory = scopeFactory;
        _dockerAvailability = dockerAvailability;
        _log = logger;
    }

    protected override TimeSpan TickInterval => Interval;

    protected override string ServiceName => nameof(BranchRebaser);

    public Task RequestAsync(
        MonitoredRepositoryId repositoryId,
        int issueNumber,
        DateTimeOffset enteredRebasePendingAt,
        string branchName,
        CancellationToken cancellationToken) =>
        Enqueue(new BranchRebaseRequest(
            new BranchRebaseKey.RebaseEpisode(repositoryId, issueNumber, enteredRebasePendingAt),
            BranchName.From(branchName)));

    public Task RequestCheckAsync(
        MonitoredRepositoryId repositoryId,
        int issueNumber,
        string branchName,
        string checkKey,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(checkKey);

        return Enqueue(new BranchRebaseRequest(
            new BranchRebaseKey.CheckEpisode(repositoryId, issueNumber, checkKey),
            BranchName.From(branchName)));
    }

    private Task Enqueue(BranchRebaseRequest request)
    {
        lock (_lock)
        {
            if (_running.Contains(request.Episode) || _queued.Exists(queued => queued.Episode == request.Episode))
            {
                return Task.CompletedTask;
            }

            _queued.Add(request);
        }

        _wake.Writer.TryWrite(true);
        return Task.CompletedTask;
    }

    /// <summary>Runs one pass and waits for every rebase it launched, so tests observe the finished rebases.</summary>
    internal async Task TickForTest(CancellationToken cancellationToken)
    {
        await TickAsync(cancellationToken);
        await WhenInFlightCompleteAsync();
    }

    /// <summary>The requests still waiting to run.</summary>
    internal IReadOnlyList<BranchRebaseRequest> Queued
    {
        get
        {
            lock (_lock)
            {
                return [.. _queued];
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
            // The stopping token cancels the in-flight rebases; the caller sends an interrupted request again.
            await WhenInFlightCompleteAsync();
        }
    }

    protected override async Task TickAsync(CancellationToken cancellationToken)
    {
        if (!_dockerAvailability.IsAvailable)
        {
            return;
        }

        List<BranchRebaseRequest> candidates;
        lock (_lock)
        {
            candidates = [.. _queued];
        }

        if (candidates.Count == 0)
        {
            return;
        }

        await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
        PublishGate hostGate = await PublishGate.ReadAsync(
            scope.ServiceProvider.GetRequiredService<IDispatchPauseQueries>(),
            scope.ServiceProvider.GetRequiredService<IRepositoryDispatchQueries>(),
            cancellationToken);

        foreach (BranchRebaseRequest request in candidates)
        {
            if (await hostGate.IsHostPausedAsync(request.Episode.RepositoryId, cancellationToken))
            {
                continue;
            }

            lock (_lock)
            {
                _queued.Remove(request);
                _running.Add(request.Episode);
            }

            Launch(request, cancellationToken);
        }
    }

    private void Launch(BranchRebaseRequest request, CancellationToken stoppingToken)
    {
        Task rebase = Task.Run(() => RebaseOneAsync(request, stoppingToken), CancellationToken.None);

        lock (_lock)
        {
            _inFlight.Add(rebase);
        }

        _ = rebase.ContinueWith(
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

    private async Task RebaseOneAsync(BranchRebaseRequest request, CancellationToken stoppingToken)
    {
        try
        {
            await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
            BranchRebase rebase = scope.ServiceProvider.GetRequiredService<BranchRebase>();
            await rebase.RunAsync(request, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Host stopping: the request is dropped, and its caller sends it again.
        }
#pragma warning disable CA1031 // One rebase's failure must not stop the others; its caller sends the request again.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _log.LogWarning(
                ex,
                "Rebasing {Branch} for issue #{IssueNumber} threw; the request is dropped for its caller to send again.",
                request.Branch.Value,
                request.Episode.IssueNumber);
        }
        finally
        {
            lock (_lock)
            {
                _running.Remove(request.Episode);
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
#pragma warning disable CA1031 // A pass failure must not stop the rebaser; the next wake retries the queued requests.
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

        // RebaseOneAsync handles its own failures, so these tasks never fault.
        return Task.WhenAll(inFlight);
    }
}
