using System.Text.RegularExpressions;

namespace Foundry.Modules.Workers.Domain.ValueObjects;

/// <summary>
/// The Language Rules and Language Skills a run loaded, and the Language Rules whose predicate or tool failed, as the
/// run's <c>FOUNDRY_LANGUAGE_RULES</c> line reported them. Each list is de-duplicated and sorted ordinally; an empty
/// list means none, never unknown.
/// </summary>
public sealed partial class LanguageLoads : IEquatable<LanguageLoads>
{
    private LanguageLoads(IReadOnlyList<string> loaded, IReadOnlyList<string> skills, IReadOnlyList<string> failed)
    {
        Loaded = loaded;
        Skills = skills;
        Failed = failed;
    }

    public IReadOnlyList<string> Loaded { get; }

    public IReadOnlyList<string> Skills { get; }

    public IReadOnlyList<string> Failed { get; }

    /// <summary>The loads, or <see langword="null"/> when any name is not a valid rule or skill name.</summary>
    public static LanguageLoads? TryCreate(IEnumerable<string> loaded, IEnumerable<string> skills, IEnumerable<string> failed)
    {
        ArgumentNullException.ThrowIfNull(loaded);
        ArgumentNullException.ThrowIfNull(skills);
        ArgumentNullException.ThrowIfNull(failed);

        return Normalized(loaded) is { } loadedNames
            && Normalized(skills) is { } skillNames
            && Normalized(failed) is { } failedNames
                ? new LanguageLoads(loadedNames, skillNames, failedNames)
                : null;
    }

    /// <summary>
    /// The loads read back from their three stored lists: <see langword="null"/> (unknown) unless all three are present
    /// and every name is valid.
    /// </summary>
    public static LanguageLoads? FromStored(
        IReadOnlyList<string>? loaded,
        IReadOnlyList<string>? skills,
        IReadOnlyList<string>? failed) =>
        loaded is not null && skills is not null && failed is not null ? TryCreate(loaded, skills, failed) : null;

    /// <summary>Whether <paramref name="name"/> can name a Language Rule or Language Skill.</summary>
    public static bool IsValidName(string? name) => name is not null && NamePattern().IsMatch(name);

    public bool Equals(LanguageLoads? other) =>
        other is not null
        && Loaded.SequenceEqual(other.Loaded, StringComparer.Ordinal)
        && Skills.SequenceEqual(other.Skills, StringComparer.Ordinal)
        && Failed.SequenceEqual(other.Failed, StringComparer.Ordinal);

    public override bool Equals(object? obj) => Equals(obj as LanguageLoads);

    public override int GetHashCode() => HashCode.Combine(HashOf(Loaded), HashOf(Skills), HashOf(Failed));

    private static string[]? Normalized(IEnumerable<string> names)
    {
        string[] copy = [.. names];

        return copy.All(IsValidName) ? [.. copy.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)] : null;
    }

    private static int HashOf(IReadOnlyList<string> names) =>
        names.Aggregate(0, (hash, name) => HashCode.Combine(hash, StringComparer.Ordinal.GetHashCode(name)));

    // Rule names come from rule file names and skill names from skill directory names; they also end Metric Entry ids.
    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9_-]*\z", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex NamePattern();
}
