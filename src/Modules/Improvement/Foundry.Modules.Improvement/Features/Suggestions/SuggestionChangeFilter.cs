using Foundry.Modules.Improvement.Domain.ValueObjects;

namespace Foundry.Modules.Improvement.Features.Suggestions;

/// <summary>A kind of change one role run made to a suggestion, as the list filters by it.</summary>
internal enum SuggestionChangeFilter
{
    Raised,
    Resighted,
    Withdrawn,
}

internal static class SuggestionChangeFilterTokens
{
    public static TokenTable<SuggestionChangeFilter> Table { get; } = new(
        ("raised", SuggestionChangeFilter.Raised),
        ("resighted", SuggestionChangeFilter.Resighted),
        ("withdrawn", SuggestionChangeFilter.Withdrawn));
}
