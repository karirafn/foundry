namespace Foundry.Modules.Improvement.Domain.ValueObjects;

/// <summary>A suggestion's estimated size. Declared smallest first, because ranking prefers the smaller effort.</summary>
internal enum Effort
{
    S,
    M,
    L,
}

internal static class EffortTokens
{
    public static TokenTable<Effort> Table { get; } = new(
        ("S", Effort.S),
        ("M", Effort.M),
        ("L", Effort.L));
}
