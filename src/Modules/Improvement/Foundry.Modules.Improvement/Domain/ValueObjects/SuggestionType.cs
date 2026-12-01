namespace Foundry.Modules.Improvement.Domain.ValueObjects;

internal enum SuggestionType
{
    Feature,
    Bug,
    Refactor,
    Documentation,
}

internal static class SuggestionTypeTokens
{
    public static TokenTable<SuggestionType> Table { get; } = new(
        ("feature", SuggestionType.Feature),
        ("bug", SuggestionType.Bug),
        ("refactor", SuggestionType.Refactor),
        ("documentation", SuggestionType.Documentation));
}
