using Foundry.Shared;

namespace Foundry.Modules.Improvement.Domain.Postmortems;

internal readonly record struct PostmortemId(Guid Value) : IStronglyTypedId<PostmortemId>
{
    public static PostmortemId New() => new(Guid.CreateVersion7());

    public static PostmortemId From(Guid value) => new(value);
}
