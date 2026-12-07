using Foundry.Shared;

namespace Foundry.Modules.Workers.Domain.ValueObjects;

public readonly record struct DispatchPauseIntervalId(Guid Value) : IStronglyTypedId<DispatchPauseIntervalId>
{
    public static DispatchPauseIntervalId From(Guid value) => new(value);

    public static DispatchPauseIntervalId New() => new(Guid.CreateVersion7());
}
