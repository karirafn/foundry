using Foundry.Shared;

namespace Foundry.Modules.Workers.Contracts;

/// <summary>Identifies one request to restore files the Diff gate reverted.</summary>
public readonly record struct RevertedFileRestoreId(Guid Value) : IStronglyTypedId<RevertedFileRestoreId>
{
    public static RevertedFileRestoreId New() => new(Guid.NewGuid());

    public static RevertedFileRestoreId From(Guid value) => new(value);
}
