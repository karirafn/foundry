using System.Collections.Concurrent;

using Foundry.Modules.Improvement.Contracts;

namespace Foundry.IntegrationTests.Modules.Improvement;

/// <summary>Records every audit snapshot the host pushes to dashboards.</summary>
internal sealed class RecordingAuditBroadcaster : IAuditBroadcaster
{
    private readonly ConcurrentQueue<AuditSnapshot> _sent = new();

    public IReadOnlyList<AuditSnapshot> Sent => [.. _sent];

    public Task BroadcastAsync(AuditSnapshot snapshot, CancellationToken cancellationToken)
    {
        _sent.Enqueue(snapshot);
        return Task.CompletedTask;
    }
}
