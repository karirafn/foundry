using Foundry.Shared;

namespace Foundry.Modules.Workers.Contracts;

/// <summary>Identifies one Checks Run: a repository's Checks Script run against one commit.</summary>
public readonly record struct ChecksRunId(Guid Value) : IStronglyTypedId<ChecksRunId>
{
    public static ChecksRunId New() => new(Guid.NewGuid());

    public static ChecksRunId From(Guid value) => new(value);
}
