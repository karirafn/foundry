namespace Foundry.Modules.Improvement.Domain.ValueObjects;

/// <summary>The wire tokens of one enum, matched ordinally, so each value has exactly one spelling.</summary>
internal sealed class TokenTable<TValue>(params (string Token, TValue Value)[] pairs)
    where TValue : struct, Enum
{
    public string ToToken(TValue value) => pairs.Single(pair => EqualityComparer<TValue>.Default.Equals(pair.Value, value)).Token;

    public TValue? FromToken(string? token)
    {
        foreach ((string candidate, TValue value) in pairs)
        {
            if (string.Equals(candidate, token, StringComparison.Ordinal))
            {
                return value;
            }
        }

        return null;
    }
}
