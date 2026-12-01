using Foundry.Modules.Improvement.Domain.Entities;

namespace Foundry.Modules.Improvement.Domain.Intake;

internal static class SuggestionRanking
{
    /// <summary>Highest benefit first, then most sightings, then smallest effort, then oldest.</summary>
    public static IReadOnlyList<Suggestion> Rank(IEnumerable<Suggestion> suggestions) =>
        [.. suggestions
            .OrderByDescending(s => s.Benefit.Value)
            .ThenByDescending(s => s.SightingCount)
            .ThenBy(s => s.Effort)
            .ThenBy(s => s.CreatedAt)];
}
