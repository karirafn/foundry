namespace Foundry.Modules.Improvement.Domain.ValueObjects;

/// <summary>How sure the role is of a suggestion. Shown to the operator; it plays no part in ranking or cut-offs.</summary>
internal enum Confidence
{
    Low,
    Medium,
    High,
}

internal static class ConfidenceTokens
{
    public static TokenTable<Confidence> Table { get; } = new(
        ("low", Confidence.Low),
        ("medium", Confidence.Medium),
        ("high", Confidence.High));
}
