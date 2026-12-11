using Foundry.Shared;

namespace Foundry.Modules.Workers.Domain.ValueObjects;

public readonly record struct HostSessionId(Guid Value) : IStronglyTypedId<HostSessionId>
{
    public static HostSessionId From(Guid value) => new(value);

    public static HostSessionId New() => new(Guid.CreateVersion7());
}
