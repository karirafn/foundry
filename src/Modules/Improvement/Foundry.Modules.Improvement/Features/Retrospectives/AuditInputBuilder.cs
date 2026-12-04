using Foundry.Modules.Settings.Contracts;
using System.Text.Json;

using Foundry.Modules.Improvement.Contracts.Queries;
using Foundry.Modules.Improvement.Domain.Audits;
using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.Intake;
using Foundry.Modules.Improvement.Domain.Measurements;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Modules.Settings.Contracts.Queries;

using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Improvement.Features.Retrospectives;

/// <summary>
/// Fixes what an opening audit's retrospective reads besides the packet: the open and filed suggestions, the closed ones within a byte budget, the
/// merged and measured ones, the monitored repositories, and the Foundry repository whose source it reads.
/// </summary>
internal sealed class AuditInputBuilder(
    DbContext dbContext,
    IMonitoredRepositoryListQueries repositoryQueries,
    IGlobalSettingsQueries settingsQueries)
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    public async Task<AuditInput> BuildAsync(CancellationToken cancellationToken)
    {
        List<Suggestion> suggestions = await dbContext.Set<Suggestion>()
            .AsNoTracking()
            .ToListAsync(cancellationToken);

        List<OpenSuggestion> open = [.. SuggestionRanking.Rank(suggestions.Where(s => s.State == SuggestionState.Open))
            .Select(s => new OpenSuggestion(s.Id.Value, s.Title.Value, s.Summary.Value, s.SightingCount))];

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
                s.StateChangedAt))]);

        List<MergedSuggestion> merged = [.. suggestions
            .Where(s => s.State is SuggestionState.Merged or SuggestionState.Measured)
            .Select(s => new MergedSuggestion(s.Id.Value, s.Title.Value, MergedAt(s)))
            .OrderByDescending(s => s.MergedAt)];

        IReadOnlyList<MonitoredRepositoryListing> repositories =
            await repositoryQueries.GetMonitoredRepositoriesAsync(cancellationToken);

        RetrospectiveSource source = await ResolveSourceAsync(cancellationToken);

        return new AuditInput(
            JsonSerializer.Serialize(new SuggestionsDocument(open, filed, closed, merged), JsonOptions),
            JsonSerializer.Serialize(repositories.Select(r => new RepositoryDocument(r.Id.Value, r.Slug)).ToList(), JsonOptions),
            TrackRecord.ToJson(suggestions),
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

    // Entries arrive newest first; the first that does not fit ends the list, so no older entry outlives a dropped newer one.
    private static List<ClosedSuggestion> WithinBudget(List<ClosedSuggestion> newestFirst)
    {
        List<ClosedSuggestion> kept = [];
        int total = 0;
        foreach (ClosedSuggestion entry in newestFirst)
        {
            total += JsonSerializer.SerializeToUtf8Bytes(entry, JsonOptions).Length;
            if (kept.Count > 0 && total > ImprovementThresholds.MaxClosedSuggestionsBytes)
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

    private sealed record OpenSuggestion(Guid Id, string Title, string Summary, int Sightings);

    private sealed record FiledSuggestion(Guid Id, string Title, string Summary, int IssueNumber);

    private sealed record ClosedSuggestion(Guid Id, string Title, string State, string Reason, DateTimeOffset ClosedAt);

    private sealed record MergedSuggestion(Guid Id, string Title, DateTimeOffset MergedAt);

    private sealed record RepositoryDocument(Guid Id, string Slug);
}
