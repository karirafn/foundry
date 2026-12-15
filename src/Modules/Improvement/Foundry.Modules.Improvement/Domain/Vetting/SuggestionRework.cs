using Foundry.Modules.Improvement.Contracts.Events;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Shared;

namespace Foundry.Modules.Improvement.Domain.Vetting;

/// <summary>Where a rework points the suggestion: at Foundry, or at the repository its cited evidence comes from.</summary>
internal enum ReworkTarget
{
    Foundry,
    Repository,
}

/// <summary>
/// The rewritten suggestion a vetting rework returns, each field passed through its value object.
/// <see cref="Evidence"/> names the cited entries the rework keeps; empty means it narrows none.
/// </summary>
internal sealed record SuggestionRework(
    SuggestionText Title,
    SuggestionText Summary,
    SuggestionText Change,
    IReadOnlyList<SuggestionText> AcceptanceCriteria,
    ReworkTarget Target,
    IReadOnlyList<string> Evidence)
{
    public static Result<SuggestionRework> Parse(SuggestionVettingRework reworked)
    {
        ArgumentNullException.ThrowIfNull(reworked);

        if (SuggestionText.Create(reworked.Title) is not Result<SuggestionText>.Success title)
        {
            return Invalid("reworked.title");
        }

        if (SuggestionText.Create(reworked.Summary) is not Result<SuggestionText>.Success summary)
        {
            return Invalid("reworked.summary");
        }

        if (SuggestionText.Create(reworked.Change) is not Result<SuggestionText>.Success change)
        {
            return Invalid("reworked.change");
        }

        List<SuggestionText> criteria = [];

        foreach (string criterion in reworked.AcceptanceCriteria ?? [])
        {
            if (SuggestionText.Create(criterion) is not Result<SuggestionText>.Success parsed)
            {
                return Invalid("reworked.acceptance_criteria");
            }

            criteria.Add(parsed.Value);
        }

        if (criteria.Count == 0)
        {
            return Invalid("reworked.acceptance_criteria");
        }

        ReworkTarget? target = reworked.Target switch
        {
            SuggestionVettingTargets.Foundry => ReworkTarget.Foundry,
            SuggestionVettingTargets.Repository => ReworkTarget.Repository,
            _ => null,
        };

        if (target is not { } knownTarget)
        {
            return Invalid("reworked.target");
        }

        return new SuggestionRework(
            title.Value,
            summary.Value,
            change.Value,
            criteria,
            knownTarget,
            [.. (reworked.Evidence ?? []).Where(e => !string.IsNullOrWhiteSpace(e)).Select(e => e.Trim()).Distinct(StringComparer.Ordinal)]);
    }

    private static Result<SuggestionRework> Invalid(string field) =>
        Result<SuggestionRework>.Fail(VettingVerdict.InvalidField(field));
}
