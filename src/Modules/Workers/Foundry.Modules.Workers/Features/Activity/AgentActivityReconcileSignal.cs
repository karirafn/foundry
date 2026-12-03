using System.Threading.Channels;

namespace Foundry.Modules.Workers.Features.Activity;

/// <summary>
/// Wakes <see cref="AgentActivityFollowerService"/> to reconcile its followers when a run is created or changes state,
/// so a run's Agent Activity appears and ends within one flush rather than one reconcile interval.
/// </summary>
internal sealed class AgentActivityReconcileSignal
{
    // Capacity 1 with DropWrite collapses repeated signals into one wake: each reconcile reads every slot-holding run.
    private readonly Channel<bool> _channel = Channel.CreateBounded<bool>(
        new BoundedChannelOptions(capacity: 1)
        {
            FullMode = BoundedChannelFullMode.DropWrite,
            SingleReader = true,
            SingleWriter = false,
        });

    public ChannelReader<bool> Reader => _channel.Reader;

    public void Signal() => _channel.Writer.TryWrite(true);
}
