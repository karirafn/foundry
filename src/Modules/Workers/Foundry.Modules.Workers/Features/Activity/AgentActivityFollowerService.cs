using System.Reflection;

using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Features.Orchestration;
using Foundry.Shared.Infrastructure;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Workers.Features.Activity;

/// <summary>
/// Publishes Agent Activity for every run that holds a Worker Slot: from its claim (<see cref="StartingRun"/>) as an
/// empty projection, then, once it is an <see cref="ActiveRun"/>, by folding its container log into an in-memory
/// <see cref="AgentActivityProjection"/>. Changed snapshots are broadcast over <c>WorkerHub</c>.
/// </summary>
/// <remarks>
/// Each follower reads its container log from the start, so after a Foundry restart the
/// projection is rebuilt by re-attaching. Followers are reconciled against the slot-holding runs on a
/// <see cref="ReconcileInterval"/> and whenever <see cref="AgentActivityReconcileSignal"/> wakes the service: a run
/// keeps its follower from <see cref="StartingRun"/> to <see cref="ActiveRun"/>, and a run leaving both has its
/// follower cancelled and its projection disposed. A follower whose log stream faults is restarted with a fresh
/// projection on the next reconcile; one whose stream ends normally (the container exited) is left to be disposed by
/// the run transition. Changes are coalesced and flushed once per tick.
/// </remarks>
internal sealed class AgentActivityFollowerService(
    IServiceScopeFactory scopeFactory,
    IWorkerOrchestrator orchestrator,
    IAgentActivityBroadcaster broadcaster,
    AgentActivityStore store,
    AgentActivityReconcileSignal reconcileSignal,
    TimeProvider timeProvider,
    ILogger<AgentActivityFollowerService> logger) : PeriodicBackgroundService(logger)
{
    private const string DocGenerationEntryAssemblyName = "GetDocument.Insider";

    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ReconcileInterval = TimeSpan.FromSeconds(10);

    // Safe without locking — PeriodicTimer loop is single-threaded.
    private readonly Dictionary<WorkerRunId, RunFollower> _followers = [];
    private DateTimeOffset? _lastReconciledAt;
    private bool _reconcileAgain;

    protected override TimeSpan TickInterval => Interval;

    protected override bool RunTickOnStartup => true;

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        // The build-time OpenAPI doc generation tool runs the app with no database to read from.
        Assembly.GetEntryAssembly()?.GetName().Name == DocGenerationEntryAssemblyName
            ? Task.CompletedTask
            : base.ExecuteAsync(stoppingToken);

    protected override Task TickAsync(CancellationToken cancellationToken)
        => ExecuteTickAsync(cancellationToken);

    internal async Task ExecuteTickAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        bool signalled = false;

        while (reconcileSignal.Reader.TryRead(out bool _))
        {
            signalled = true;
        }

        if (signalled || _reconcileAgain || _lastReconciledAt is null || now - _lastReconciledAt >= ReconcileInterval)
        {
            await ReconcileAsync(cancellationToken);
            _lastReconciledAt = now;

            // A signal can fire before its transition commits (domain events dispatch inside the transaction), so the
            // reconcile it woke may still read the old state; the next tick reads again.
            _reconcileAgain = signalled;
        }

        await FlushAsync(cancellationToken);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);

        foreach (RunFollower follower in _followers.Values)
        {
            await follower.DisposeAsync();
        }

        _followers.Clear();
    }

    private async Task ReconcileAsync(CancellationToken cancellationToken)
    {
        List<WorkerRun> slotHoldingRuns;

        await using (AsyncServiceScope scope = scopeFactory.CreateAsyncScope())
        {
            DbContext db = scope.ServiceProvider.GetRequiredService<DbContext>();
            slotHoldingRuns = await db.Set<WorkerRun>()
                .AsNoTracking()
                .Where(WorkerRun.HoldsSlot)
                .ToListAsync(cancellationToken);
        }

        HashSet<WorkerRunId> runIds = [.. slotHoldingRuns.Select(r => r.Id)];

        foreach (RunFollower ended in _followers.Values.Where(f => !runIds.Contains(f.WorkerRunId)).ToList())
        {
            _followers.Remove(ended.WorkerRunId);
            await ended.DisposeAsync();
            store.Remove(ended.WorkerRunId);
            await TryBroadcastAsync(
                () => broadcaster.BroadcastEndedAsync(
                    new AgentActivityEnded(ended.WorkerRunId, ended.IssueId),
                    cancellationToken),
                ended.WorkerRunId);
        }

        foreach (WorkerRun run in slotHoldingRuns)
        {
            _followers.TryGetValue(run.Id, out RunFollower? existing);

            if (run is not ActiveRun active)
            {
                if (existing is null)
                {
                    _followers[run.Id] = RunFollower.Create(run.Id, run.IssueId?.Value, run.Role.Name, run.CreatedAt, publishEmpty: true);
                }

                continue;
            }

            if (existing is null)
            {
                RunFollower follower = RunFollower.Create(run.Id, run.IssueId?.Value, run.Role.Name, run.CreatedAt, publishEmpty: true);
                follower.Attach(active.ContainerId.Value, orchestrator, timeProvider, logger);
                _followers[run.Id] = follower;
                continue;
            }

            if (!existing.IsAttached)
            {
                existing.Attach(active.ContainerId.Value, orchestrator, timeProvider, logger);
                continue;
            }

            if (!existing.IsFaulted)
            {
                continue;
            }

            await existing.DisposeAsync();
            RunFollower reattached = RunFollower.Create(run.Id, run.IssueId?.Value, run.Role.Name, run.CreatedAt, publishEmpty: false);
            reattached.Attach(active.ContainerId.Value, orchestrator, timeProvider, logger);
            _followers[run.Id] = reattached;
        }
    }

    private async Task FlushAsync(CancellationToken cancellationToken)
    {
        foreach (RunFollower follower in _followers.Values)
        {
            if (follower.TakeChangedSnapshot() is not { } snapshot)
            {
                continue;
            }

            store.Set(snapshot);
            await TryBroadcastAsync(
                () => broadcaster.BroadcastActivityAsync(snapshot, cancellationToken),
                follower.WorkerRunId);
        }
    }

    private async Task TryBroadcastAsync(Func<Task> broadcast, WorkerRunId workerRunId)
    {
        try
        {
            await broadcast();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Presentation-only: a failed broadcast is superseded by the next snapshot.
            logger.LogWarning(ex, "Failed to broadcast agent activity for run {WorkerRunId}", workerRunId);
        }
    }

    private sealed class RunFollower : IAsyncDisposable
    {
        private readonly Lock _gate = new();
        private readonly AgentActivityProjection _projection = new();
        private readonly CancellationTokenSource _cts = new();
        private Task _pump = Task.CompletedTask;
        private bool _changed;
        private volatile bool _faulted;

        private RunFollower(WorkerRunId workerRunId, Guid? issueId, string role, DateTimeOffset createdAt, bool changed)
        {
            WorkerRunId = workerRunId;
            IssueId = issueId;
            Role = role;
            CreatedAt = createdAt;
            _changed = changed;
        }

        public WorkerRunId WorkerRunId { get; }

        public Guid? IssueId { get; }

        public string Role { get; }

        public DateTimeOffset CreatedAt { get; }

        public bool IsFaulted => _faulted;

        public bool IsAttached { get; private set; }

        /// <summary>
        /// A follower with an empty projection and no log to read yet. With <paramref name="publishEmpty"/> its first
        /// flush publishes that empty snapshot, so a run is shown from its claim rather than from its first event.
        /// </summary>
        public static RunFollower Create(
            WorkerRunId workerRunId,
            Guid? issueId,
            string role,
            DateTimeOffset createdAt,
            bool publishEmpty)
            => new(workerRunId, issueId, role, createdAt, publishEmpty);

        public void Attach(
            string containerId,
            IWorkerOrchestrator orchestrator,
            TimeProvider timeProvider,
            ILogger logger)
        {
            IsAttached = true;
            _pump = Task.Run(() => PumpAsync(containerId, orchestrator, timeProvider, logger));
        }

        public AgentActivity? TakeChangedSnapshot()
        {
            lock (_gate)
            {
                if (!_changed)
                {
                    return null;
                }

                _changed = false;
                return _projection.Snapshot(WorkerRunId, IssueId, Role, CreatedAt);
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _cts.CancelAsync();

            try
            {
                await _pump;
            }
            catch (OperationCanceledException)
            {
                // Expected on cancellation.
            }

            _cts.Dispose();
        }

        private async Task PumpAsync(
            string containerId,
            IWorkerOrchestrator orchestrator,
            TimeProvider timeProvider,
            ILogger logger)
        {
            CancellationToken cancellationToken = _cts.Token;

            try
            {
                await foreach (string line in orchestrator.StreamLogsAsync(containerId, cancellationToken))
                {
                    lock (_gate)
                    {
                        _changed |= _projection.Apply(line, timeProvider.GetUtcNow());
                    }
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // The pump must never throw into dispose: once cancelled (run transition or host
                // shutdown) the follower is finished, even if the stream faulted while cancelling.
                if (cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                _faulted = true;
                logger.LogWarning(
                    ex,
                    "Agent activity follower for run {WorkerRunId} stopped; it will re-attach on the next reconcile",
                    WorkerRunId);
            }
        }
    }
}
