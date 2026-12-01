using Foundry.Shared;

namespace Foundry.Modules.Improvement.Domain.ValueObjects;

/// <summary>A required piece of a suggestion's prose (title, summary, change or one acceptance criterion): never blank.</summary>
internal sealed record SuggestionText
{
    private SuggestionText(string value)
    {
        Value = value;
    }

    public string Value { get; }

    public static Result<SuggestionText> Create(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? Result<SuggestionText>.Fail(new Error("Improvement.BlankText", "The text must not be blank."))
            : Result<SuggestionText>.Ok(new SuggestionText(value.Trim()));

    public static SuggestionText FromStored(string value) => new(value);
}
