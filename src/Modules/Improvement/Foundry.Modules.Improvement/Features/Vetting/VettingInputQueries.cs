using System.Text.Json;

using Foundry.Modules.Improvement.Contracts.Events;
using Foundry.Modules.Improvement.Contracts.Queries;
using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.Intake;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Contracts;

using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Improvement.Features.Vetting;

/// <summary>
/// Reads a vetting run's input when it starts: the suggestion's current version with its cited entries, and the
/// dismissals that stand for what the operator does not want, for the same targets a postmortem of the suggestion's
/// target is shown, newest first within <see cref="ImprovementThresholds.MaxClosedSuggestionsBytes"/>.
/// </summary>
internal sealed class VettingInputQueries(DbContext dbContext) : IVettingInputQueries
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    public async Task<VettingInput?> GetVettingInputAsync(Guid suggestionId, Guid vettingId, CancellationToken cancellationToken)
    {
        SuggestionId id = SuggestionId.From(suggestionId);
        Suggestion? suggestion = await dbContext.Set<Suggestion>()
            .AsNoTracking()
            .SingleOrDefaultAsync(s => s.Id == id, cancellationToken);

        if (suggestion is not { State: SuggestionState.Vetting } || suggestion.CurrentVettingId != vettingId)
        {
            return null;
        }

        MonitoredRepositoryId? target = suggestion.TargetRepositoryId;
        List<Suggestion> closed = await dbContext.Set<Suggestion>()
            .AsNoTracking()
            .Where(s => s.TargetRepositoryId == null || s.TargetRepositoryId == target)
            .Where(s => s.State == SuggestionState.Dismissed || s.State == SuggestionState.ClosedUnmerged)
            .ToListAsync(cancellationToken);

        List<Dismissal> dismissals = WithinBudget([.. closed
            .Select(s => (Suggestion: s, Entered: EnteringChange(s)))
            .Where(c => c.Suggestion.State == SuggestionState.ClosedUnmerged || c.Entered is { WorkerRunId: null })
            .OrderByDescending(c => c.Suggestion.StateChangedAt)
            .Select(c => new Dismissal(
                c.Suggestion.Id.Value,
                c.Suggestion.Title.Value,
                SuggestionStateTokens.Table.ToToken(c.Suggestion.State),
                c.Entered?.Reason ?? string.Empty))]);

        SuggestionDocument document = new(
            suggestion.Title.Value,
            suggestion.Summary.Value,
            suggestion.Change.Value,
            [.. suggestion.AcceptanceCriteria.Select(c => c.Value)],
            target is null ? SuggestionVettingTargets.Foundry : SuggestionVettingTargets.Repository,
            [.. suggestion.CitedEntries.Select(e => new EvidenceEntry(e.EntryId, e.Definition))]);

        return new VettingInput(
            suggestion.Id.Value,
            vettingId,
            suggestion.Round,
            target?.Value,
            JsonSerializer.Serialize(document, JsonOptions),
            JsonSerializer.Serialize(dismissals, JsonOptions));
    }

    private static SuggestionStateChange? EnteringChange(Suggestion suggestion) =>
        suggestion.StateHistory.Where(c => c.To == suggestion.State).MaxBy(c => c.ChangedAt);

    // The newest entry is always kept; the first that does not fit ends the list.
    private static List<Dismissal> WithinBudget(List<Dismissal> newestFirst)
    {
        List<Dismissal> kept = [];
        int total = 0;

        foreach (Dismissal dismissal in newestFirst)
        {
            total += JsonSerializer.SerializeToUtf8Bytes(dismissal, JsonOptions).Length;

            if (kept.Count > 0 && total > ImprovementThresholds.MaxClosedSuggestionsBytes)
            {
                break;
            }

            kept.Add(dismissal);
        }

        return kept;
    }

    private sealed record SuggestionDocument(
        string Title,
        string Summary,
        string Change,
        IReadOnlyList<string> AcceptanceCriteria,
        string Target,
        IReadOnlyList<EvidenceEntry> Evidence);

    private sealed record EvidenceEntry(string EntryId, string Definition);

    private sealed record Dismissal(Guid Id, string Title, string State, string Reason);
}
