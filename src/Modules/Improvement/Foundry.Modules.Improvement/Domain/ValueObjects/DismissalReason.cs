using Foundry.Shared;

namespace Foundry.Modules.Improvement.Domain.ValueObjects;

/// <summary>Why the operator dismissed a suggestion: 1 to <see cref="MaxLength"/> characters once trimmed.</summary>
internal sealed record DismissalReason
{
    public const int MaxLength = 300;
    public const string InvalidCode = "Improvement.InvalidDismissalReason";

    private DismissalReason(SuggestionText text)
    {
        Text = text;
    }

    public SuggestionText Text { get; }

    public static Result<DismissalReason> Create(string? value)
    {
        string trimmed = value?.Trim() ?? string.Empty;

        if (trimmed.Length is 0 or > MaxLength)
        {
            return Result<DismissalReason>.Fail(new Error(
                InvalidCode,
                $"A dismissal reason must be 1 to {MaxLength} characters, got {trimmed.Length}."));
        }

        return SuggestionText.Create(trimmed) switch
        {
            Result<SuggestionText>.Success { Value: var text } => Result<DismissalReason>.Ok(new DismissalReason(text)),
            Result<SuggestionText>.Failure failure => Result<DismissalReason>.Fail(failure.Error),
            _ => throw new System.Diagnostics.UnreachableException(),
        };
    }
}
