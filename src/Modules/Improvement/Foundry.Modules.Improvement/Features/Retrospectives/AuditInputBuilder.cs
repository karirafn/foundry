using Foundry.Modules.Settings.Contracts;
using System.Text.Json;

using Foundry.Modules.Improvement.Contracts.Queries;
using Foundry.Modules.Improvement.Domain.Audits;
using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.Intake;
using Foundry.Modules.Improvement.Domain.Measurements;
using Foundry.Modules.Improvement.Domain.Packet;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Modules.Settings.Contracts.Queries;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;

using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Improvement.Features.Retrospectives;

/// <summary>
/// Fixes what an opening audit's retrospective reads besides the packet: the open, vetting and filed suggestions, the closed ones within a byte budget, the
/// merged and measured ones, the monitored repositories, the friction notes of the packet's window within a byte budget,
/// and the Foundry repository whose source it reads.
/// </summary>
internal sealed class AuditInputBuilder(
    DbContext dbContext,
    IMonitoredRepositoryListQueries repositoryQueries,
    IGlobalSettingsQueries settingsQueries,
    IWorkerMetricsQueries workerMetrics)
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    public async Task<AuditInput> BuildAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        List<Suggestion> suggestions = await dbContext.Set<Suggestion>()
            .AsNoTracking()
            .ToListAsync(cancellationToken);

        List<OpenSuggestion> open = [.. SuggestionRanking.Rank(suggestions.Where(s => s.State is SuggestionState.Open or SuggestionState.Vetting))
            .Select(s => new OpenSuggestion(
                s.Id.Value,
                s.Title.Value,
                s.Summary.Value,
                s.SightingCount,
                SuggestionStateTokens.Table.ToToken(s.State)))];

        List<FiledSuggestion> filed = [.. suggestions
            .Where(s => s.State == SuggestionState.IssueCreated && s.FiledIssueNumber is not null)
            .OrderByDescending(s => s.StateChangedAt)
            .Select(s => new FiledSuggestion(s.Id.Value, s.Title.Value, s.Summary.Value, s.FiledIssueNumber!.Value))];

        List<ClosedSuggestion> closed = WithinBudget([.. suggestions
            .Where(s => s.State is SuggestionState.Dismissed
                or SuggestionState.Withdrawn
                or SuggestionState.Stale
                or SuggestionState.ClosedUnmerged)
            .OrderByDescending(s => s.StateChangedAt)
            .Select(s => new ClosedSuggestion(
                s.Id.Value,
                s.Title.Value,
                SuggestionStateTokens.Table.ToToken(s.State),
                ReasonOfCurrentState(s),
                s.StateChangedAt))], ImprovementThresholds.MaxClosedSuggestionsBytes);

        List<MergedSuggestion> merged = [.. suggestions
            .Where(s => s.State is SuggestionState.Merged or SuggestionState.Measured)
            .Select(s => new MergedSuggestion(s.Id.Value, s.Title.Value, MergedAt(s)))
            .OrderByDescending(s => s.MergedAt)];

        IReadOnlyList<MonitoredRepositoryListing> repositories =
            await repositoryQueries.GetMonitoredRepositoriesAsync(cancellationToken);

        IReadOnlyList<FrictionNote> notes =
            await workerMetrics.GetFrictionNotesAsync(now - ImprovementMetricIds.Window, now, cancellationToken);

        RetrospectiveSource source = await ResolveSourceAsync(cancellationToken);

        return new AuditInput(
            JsonSerializer.Serialize(new SuggestionsDocument(open, filed, closed, merged), JsonOptions),
            JsonSerializer.Serialize(repositories.Select(r => new RepositoryDocument(r.Id.Value, r.Slug)).ToList(), JsonOptions),
            TrackRecord.ToJson(suggestions),
            FrictionToJson(notes),
            [.. open.Select(s => s.Id), .. filed.Select(s => s.Id), .. closed.Select(s => s.Id), .. merged.Select(s => s.Id)],
            [.. repositories.Select(r => r.Id.Value)],
            source is RetrospectiveSource.Repository repository ? repository.MonitoredRepositoryId : null,
            source is RetrospectiveSource.Unavailable unavailable ? unavailable.Reason : null);
    }

    private async Task<RetrospectiveSource> ResolveSourceAsync(CancellationToken cancellationToken) =>
        await settingsQueries.GetFoundryRepositoryIdAsync(cancellationToken) switch
        {
            FoundryRepositorySetting.Monitored monitored => new RetrospectiveSource.Repository(monitored.RepositoryId),
            FoundryRepositorySetting.RepositoryRemoved => new RetrospectiveSource.Unavailable(SourceUnavailableReasons.RepositoryRemoved),
            _ => new RetrospectiveSource.Unavailable(SourceUnavailableReasons.RepositoryUnset),
        };

    private static string? FrictionToJson(IReadOnlyList<FrictionNote> notes)
    {
        if (notes.Count == 0)
        {
            return null;
        }

        List<List<FrictionNote>> byCategory = [.. notes
            .GroupBy(note => note.Category, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => group.OrderByDescending(note => note.EndedAt).ToList())];

        // Round-robin across categories, so a burst in one category cannot crowd the others out of the budget.
        IEnumerable<FrictionNote> roundRobin = Enumerable.Range(0, byCategory.Max(category => category.Count))
            .SelectMany(round => byCategory.Where(category => round < category.Count).Select(category => category[round]));

        List<FrictionNote> ordered = [.. roundRobin];
        int keptCount = WithinBudget(ordered.Select(ToEntry), ImprovementThresholds.MaxFrictionNotesBytes).Count;

        List<FrictionGroup> groups = [.. ordered
            .Take(keptCount)
            .GroupBy(note => note.Category, ToEntry, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => new FrictionGroup(group.Key, WorkerMetricIds.Friction(group.Key).Id, [.. group]))];

        return JsonSerializer.Serialize(new FrictionDocument(groups), JsonOptions);
    }

    private static FrictionNoteEntry ToEntry(FrictionNote note) =>
        new(note.RunId.Value, note.Role, note.IssueId, note.RepositoryId?.Value, note.Note, note.EndedAt);

    // The first entry is always kept; the first that does not fit ends the list, so no later entry outlives a dropped
    // earlier one.
    private static List<T> WithinBudget<T>(IEnumerable<T> ordered, int maxBytes)
    {
        List<T> kept = [];
        int total = 0;
        foreach (T entry in ordered)
        {
            total += JsonSerializer.SerializeToUtf8Bytes(entry, JsonOptions).Length;
            if (kept.Count > 0 && total > maxBytes)
            {
                break;
            }

            kept.Add(entry);
        }

        return kept;
    }

    private static string ReasonOfCurrentState(Suggestion suggestion) =>
        suggestion.StateHistory.Where(change => change.To == suggestion.State).MaxBy(change => change.ChangedAt)?.Reason ?? string.Empty;

    // A measured suggestion keeps the time it was merged in its history; a merged one entered its state then.
    private static DateTimeOffset MergedAt(Suggestion suggestion) =>
        suggestion.StateHistory.Where(change => change.To == SuggestionState.Merged).MaxBy(change => change.ChangedAt)?.ChangedAt
            ?? suggestion.StateChangedAt;

    private sealed record SuggestionsDocument(
        IReadOnlyList<OpenSuggestion> Open,
        IReadOnlyList<FiledSuggestion> Filed,
        IReadOnlyList<ClosedSuggestion> Closed,
        IReadOnlyList<MergedSuggestion> Merged);

    // State is open or vetting: a suggestion in vetting is cited like an open one, so it is not proposed again.
    private sealed record OpenSuggestion(Guid Id, string Title, string Summary, int Sightings, string State);

    private sealed record FiledSuggestion(Guid Id, string Title, string Summary, int IssueNumber);

    private sealed record ClosedSuggestion(Guid Id, string Title, string State, string Reason, DateTimeOffset ClosedAt);

    private sealed record MergedSuggestion(Guid Id, string Title, DateTimeOffset MergedAt);

    private sealed record RepositoryDocument(Guid Id, string Slug);

    private sealed record FrictionDocument(IReadOnlyList<FrictionGroup> Groups);

    private sealed record FrictionGroup(string Category, string EntryId, IReadOnlyList<FrictionNoteEntry> Notes);

    private sealed record FrictionNoteEntry(Guid RunId, string Role, Guid? IssueId, Guid? RepositoryId, string Note, DateTimeOffset EndedAt);
}
