using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities.States;

namespace Foundry.Modules.Workers.Features.Dispatch;

/// <summary>
/// The <see cref="StartingRun"/>s the <see cref="WorkerRunStarter"/> in this process is driving. The registry lives in
/// memory, so a host restart ends all ownership and hands every unfinished start to <see cref="StaleStartingRunService"/>.
/// </summary>
internal sealed class StartingRunOwnership
{
    private readonly Lock _lock = new();
    private readonly HashSet<WorkerRunId> _owned = [];

    public bool IsOwned(WorkerRunId workerRunId)
    {
        lock (_lock)
        {
            return _owned.Contains(workerRunId);
        }
    }

    internal void Own(WorkerRunId workerRunId)
    {
        lock (_lock)
        {
            _owned.Add(workerRunId);
        }
    }

    internal void Release(WorkerRunId workerRunId)
    {
        lock (_lock)
        {
            _owned.Remove(workerRunId);
        }
    }
}
