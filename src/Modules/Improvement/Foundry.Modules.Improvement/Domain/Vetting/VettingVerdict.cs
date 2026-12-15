using Foundry.Modules.Improvement.Contracts.Events;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Shared;

namespace Foundry.Modules.Improvement.Domain.Vetting;

/// <summary>What a vetting run decided about one version of a suggestion, with the vetter's reason.</summary>
internal abstract record VettingVerdict(string Reason)
{
    public const string InvalidCode = "verdict_invalid";

    /// <summary>The premise and the change stand: the suggestion opens.</summary>
    public sealed record Holds(string Reason) : VettingVerdict(Reason);

    /// <summary>Part of the suggestion stands: <paramref name="Rework"/> replaces it and is vetted afresh.</summary>
    public sealed record Reworked(string Reason, SuggestionRework Rework) : VettingVerdict(Reason);

    /// <summary>The suggestion does not stand: it is dismissed with the reason.</summary>
    public sealed record Dismissed(string Reason) : VettingVerdict(Reason);

    /// <summary>
    /// Builds the verdict from its wire form, or fails with <see cref="InvalidCode"/> and the first field that did not
    /// build: a reworked text is required for a rework and refused for the others.
    /// </summary>
    public static Result<VettingVerdict> Parse(string? verdict, string? reason, SuggestionVettingRework? reworked)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            return Invalid("reason");
        }

        string trimmed = reason.Trim();

        switch (verdict)
        {
            case SuggestionVettingVerdicts.Holds when reworked is null:
                return new Holds(trimmed);
            case SuggestionVettingVerdicts.Dismiss when reworked is null:
                return new Dismissed(trimmed);
            case SuggestionVettingVerdicts.Rework when reworked is not null:
                return SuggestionRework.Parse(reworked) switch
                {
                    Result<SuggestionRework>.Success success => new Reworked(trimmed, success.Value),
                    Result<SuggestionRework>.Failure failure => Result<VettingVerdict>.Fail(failure.Error),
                    _ => throw new System.Diagnostics.UnreachableException(),
                };
            case SuggestionVettingVerdicts.Holds or SuggestionVettingVerdicts.Dismiss or SuggestionVettingVerdicts.Rework:
                return Invalid("reworked");
            default:
                return Invalid("verdict");
        }
    }

    internal static Error InvalidField(string field) => new(InvalidCode, field);

    private static Result<VettingVerdict> Invalid(string field) => Result<VettingVerdict>.Fail(InvalidField(field));
}
