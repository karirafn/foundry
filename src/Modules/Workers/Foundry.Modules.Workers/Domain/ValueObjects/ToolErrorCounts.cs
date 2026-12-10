namespace Foundry.Modules.Workers.Domain.ValueObjects;

/// <summary>
/// How many tool calls failed in a run's transcript, by tool name, and how many times a failed <c>Bash</c> call reported
/// a binary as not found, by binary name, and how many times a failed <c>StructuredOutput</c> call named its first
/// violated schema path, by that path. Counted per occurrence, so they stay countable after the transcript is pruned.
/// </summary>
public sealed class ToolErrorCounts : IEquatable<ToolErrorCounts>
{
    private ToolErrorCounts(
        IReadOnlyDictionary<string, int> failedToolCalls,
        IReadOnlyDictionary<string, int> missingBinaries,
        IReadOnlyDictionary<string, int> structuredOutputViolations)
    {
        FailedToolCalls = failedToolCalls;
        MissingBinaries = missingBinaries;
        StructuredOutputViolations = structuredOutputViolations;
    }

    /// <summary>A captured transcript in which no tool call failed: zero, not unknown.</summary>
    public static ToolErrorCounts None { get; } = new(
        new Dictionary<string, int>(StringComparer.Ordinal),
        new Dictionary<string, int>(StringComparer.Ordinal),
        new Dictionary<string, int>(StringComparer.Ordinal));

    public IReadOnlyDictionary<string, int> FailedToolCalls { get; }

    public IReadOnlyDictionary<string, int> MissingBinaries { get; }

    public IReadOnlyDictionary<string, int> StructuredOutputViolations { get; }

    /// <exception cref="ArgumentException">A name is empty or a count is below one.</exception>
    public static ToolErrorCounts Create(
        IReadOnlyDictionary<string, int> failedToolCalls,
        IReadOnlyDictionary<string, int> missingBinaries,
        IReadOnlyDictionary<string, int> structuredOutputViolations)
    {
        ArgumentNullException.ThrowIfNull(failedToolCalls);
        ArgumentNullException.ThrowIfNull(missingBinaries);
        ArgumentNullException.ThrowIfNull(structuredOutputViolations);

        return new ToolErrorCounts(
            Validated(failedToolCalls, nameof(failedToolCalls)),
            Validated(missingBinaries, nameof(missingBinaries)),
            Validated(structuredOutputViolations, nameof(structuredOutputViolations)));
    }

    public bool Equals(ToolErrorCounts? other) =>
        other is not null
        && SameCounts(FailedToolCalls, other.FailedToolCalls)
        && SameCounts(MissingBinaries, other.MissingBinaries)
        && SameCounts(StructuredOutputViolations, other.StructuredOutputViolations);

    public override bool Equals(object? obj) => Equals(obj as ToolErrorCounts);

    public override int GetHashCode() => HashCode.Combine(HashOf(FailedToolCalls), HashOf(MissingBinaries), HashOf(StructuredOutputViolations));

    private static Dictionary<string, int> Validated(IReadOnlyDictionary<string, int> counts, string parameterName)
    {
        Dictionary<string, int> copy = new(StringComparer.Ordinal);

        foreach ((string name, int count) in counts)
        {
            if (string.IsNullOrEmpty(name))
            {
                throw new ArgumentException("A counted name is not empty.", parameterName);
            }

            if (count < 1)
            {
                throw new ArgumentException($"The count for '{name}' is at least one; a name with no occurrence is left out.", parameterName);
            }

            copy[name] = count;
        }

        return copy;
    }

    private static bool SameCounts(IReadOnlyDictionary<string, int> left, IReadOnlyDictionary<string, int> right) =>
        left.Count == right.Count
        && left.All(pair => right.TryGetValue(pair.Key, out int count) && count == pair.Value);

    // Order-independent, so two equal dictionaries hash alike whatever order they were filled in.
    private static int HashOf(IReadOnlyDictionary<string, int> counts) =>
        counts.Aggregate(0, (hash, pair) => hash ^ HashCode.Combine(StringComparer.Ordinal.GetHashCode(pair.Key), pair.Value));
}
