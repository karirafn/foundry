using System.Collections.Concurrent;

using Foundry.Modules.Monitoring.Contracts;

namespace Foundry.Testing;

public sealed class RecordingRepositoryEligibilityBroadcaster : IRepositoryEligibilityBroadcaster
{
    private readonly ConcurrentQueue<MonitoredRepositoryId> _changed = new();

    public IReadOnlyList<MonitoredRepositoryId> Changed => [.. _changed];

    public Exception? ThrowOnSend { get; set; }

    public Task RepositoryEligibilityChangedAsync(MonitoredRepositoryId repositoryId, CancellationToken cancellationToken)
    {
        if (ThrowOnSend is { } exception)
        {
            return Task.FromException(exception);
        }

        _changed.Enqueue(repositoryId);
        return Task.CompletedTask;
    }
}
