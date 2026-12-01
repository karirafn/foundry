using Foundry.Shared;

namespace Foundry.Modules.Improvement.Domain.ValueObjects;

internal readonly record struct SuggestionId(Guid Value) : IStronglyTypedId<SuggestionId>
{
    public static SuggestionId New() => new(Guid.CreateVersion7());

    public static SuggestionId From(Guid value) => new(value);
}
