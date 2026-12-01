namespace Foundry.Modules.Workers.Domain.ValueObjects;

/// <summary>What kind of friction a role run reported: the verdict schema's fixed, countable categories.</summary>
public enum FrictionCategory
{
    MissingTool,
    UnclearSpec,
    MissingContext,
    Environment,
    SlowFeedback,
    Other,
}

/// <summary>The verdict schema's <c>category</c> tokens, which are also how a stored friction item names its category.</summary>
public static class FrictionCategoryTokens
{
    private static readonly IReadOnlyList<KeyValuePair<string, FrictionCategory>> Tokens =
    [
        new("missing_tool", FrictionCategory.MissingTool),
        new("unclear_spec", FrictionCategory.UnclearSpec),
        new("missing_context", FrictionCategory.MissingContext),
        new("environment", FrictionCategory.Environment),
        new("slow_feedback", FrictionCategory.SlowFeedback),
        new("other", FrictionCategory.Other),
    ];

    /// <summary>Every token, in the schema's order.</summary>
    public static IReadOnlyList<string> All { get; } = [.. Tokens.Select(pair => pair.Key)];

    public static string ToToken(FrictionCategory category) =>
        Tokens.Single(pair => pair.Value == category).Key;

    /// <summary>Returns the category <paramref name="token"/> names, or <see langword="null"/> for a token outside the schema's list.</summary>
    public static FrictionCategory? FromToken(string token)
    {
        foreach (KeyValuePair<string, FrictionCategory> pair in Tokens)
        {
            if (string.Equals(pair.Key, token, StringComparison.Ordinal))
            {
                return pair.Value;
            }
        }

        return null;
    }
}

/// <summary>
/// One piece of friction a role run reported in its verdict: a category code can count and a short note. The note is
/// untrusted model text.
/// </summary>
public sealed record FrictionItem
{
    /// <summary>The most items one verdict may report.</summary>
    public const int MaxItems = 3;

    /// <summary>The longest note kept, counted in UTF-16 code units.</summary>
    public const int NoteMaxLength = 200;

    private FrictionItem(FrictionCategory category, string note)
    {
        Category = category;
        Note = note;
    }

    public FrictionCategory Category { get; }

    public string Note { get; }

    /// <summary>Returns the item, or <see langword="null"/> when <paramref name="note"/> is empty or longer than <see cref="NoteMaxLength"/>.</summary>
    public static FrictionItem? TryCreate(FrictionCategory category, string note)
    {
        ArgumentNullException.ThrowIfNull(note);

        if (note.Length == 0 || note.Length > NoteMaxLength)
        {
            return null;
        }

        return new FrictionItem(category, note);
    }
}
