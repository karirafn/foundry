using System.Text;

using Foundry.Modules.Improvement.Contracts.Queries;
using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.Intake;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Contracts;

using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Improvement.Features.Postmortems;

/// <summary>
/// Reads the suggestions a postmortem is given when its run starts, so the list matches the state at that moment. Over
/// <see cref="ImprovementThresholds.PostmortemSuggestionsMaxBytes"/>, closed entries go first, oldest first, then open
/// and vetting ones, lowest ranked first, then filed and merged ones, oldest first; one entry always stays.
/// </summary>
internal sealed class PostmortemSuggestionQueries(DbContext dbContext) : IPostmortemSuggestionQueries
{
    public async Task<IReadOnlyList<PostmortemSuggestionEntry>> GetPostmortemSuggestionsAsync(
        Guid monitoredRepositoryId,
        CancellationToken cancellationToken)
    {
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.From(monitoredRepositoryId);

        List<Suggestion> suggestions = await dbContext.Set<Suggestion>()
            .AsNoTracking()
            .Where(s => s.TargetRepositoryId == null || s.TargetRepositoryId == repositoryId)
            .Where(s => s.State == SuggestionState.Open
                || s.State == SuggestionState.Vetting
                || s.State == SuggestionState.IssueCreated
                || s.State == SuggestionState.Merged
                || s.State == SuggestionState.Dismissed
                || s.State == SuggestionState.ClosedUnmerged)
            .ToListAsync(cancellationToken);

        List<Suggestion> openBestFirst = [.. SuggestionRanking.Rank(suggestions.Where(s => s.State is SuggestionState.Open or SuggestionState.Vetting))];
        List<Suggestion> filedOldestFirst = OldestFirst(suggestions.Where(s => s.State is SuggestionState.IssueCreated or SuggestionState.Merged));
        List<Suggestion> closedOldestFirst = OldestFirst(suggestions.Where(s => s.State is SuggestionState.Dismissed or SuggestionState.ClosedUnmerged));

        HashSet<SuggestionId> kept = WithinBudget([
            .. closedOldestFirst,
            .. Enumerable.Reverse(openBestFirst),
            .. filedOldestFirst,
        ]);

        return [
            .. openBestFirst.Where(s => kept.Contains(s.Id)).Select(ToEntry),
            .. Enumerable.Reverse(filedOldestFirst).Where(s => kept.Contains(s.Id)).Select(ToEntry),
            .. Enumerable.Reverse(closedOldestFirst).Where(s => kept.Contains(s.Id)).Select(ToEntry),
        ];
    }

    private static List<Suggestion> OldestFirst(IEnumerable<Suggestion> suggestions) =>
        [.. suggestions.OrderBy(s => s.StateChangedAt).ThenBy(s => s.CreatedAt)];

    // Drops entries from the front of the drop order until the rest fit, keeping at least one.
    private static HashSet<SuggestionId> WithinBudget(List<Suggestion> inDropOrder)
    {
        int total = inDropOrder.Sum(Size);
        int dropped = 0;

        while (total > ImprovementThresholds.PostmortemSuggestionsMaxBytes && inDropOrder.Count - dropped > 1)
        {
            total -= Size(inDropOrder[dropped]);
            dropped++;
        }

        return [.. inDropOrder.Skip(dropped).Select(s => s.Id)];
    }

    private static int Size(Suggestion suggestion) =>
        Encoding.UTF8.GetByteCount(suggestion.Id.Value.ToString())
            + Encoding.UTF8.GetByteCount(suggestion.Title.Value)
            + Encoding.UTF8.GetByteCount(TextOf(suggestion));

    private static PostmortemSuggestionEntry ToEntry(Suggestion suggestion)
    {
        string state = SuggestionStateTokens.Table.ToToken(suggestion.State);

        return IsActive(suggestion)
            ? new PostmortemSuggestionEntry.Active(suggestion.Id.Value, state, suggestion.Title.Value, suggestion.Summary.Value)
            : new PostmortemSuggestionEntry.Closed(suggestion.Id.Value, state, suggestion.Title.Value, ReasonOfCurrentState(suggestion));
    }

    private static bool IsActive(Suggestion suggestion) =>
        suggestion.State is SuggestionState.Open or SuggestionState.Vetting or SuggestionState.IssueCreated or SuggestionState.Merged;

    private static string TextOf(Suggestion suggestion) =>
        IsActive(suggestion)
            ? suggestion.Summary.Value
            : ReasonOfCurrentState(suggestion);

    private static string ReasonOfCurrentState(Suggestion suggestion) =>
        suggestion.StateHistory.Where(change => change.To == suggestion.State).MaxBy(change => change.ChangedAt)?.Reason ?? string.Empty;
}
