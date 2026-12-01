using Foundry.Shared;

namespace Foundry.Modules.Improvement.Domain.Packet;

internal readonly record struct MetricsPacketId(Guid Value) : IStronglyTypedId<MetricsPacketId>
{
    public static MetricsPacketId New() => new(Guid.CreateVersion7());

    public static MetricsPacketId From(Guid value) => new(value);
}
