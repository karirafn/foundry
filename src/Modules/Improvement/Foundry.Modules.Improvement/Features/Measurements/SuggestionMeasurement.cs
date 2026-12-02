using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.Intake;
using Foundry.Modules.Improvement.Domain.Measurements;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Improvement.Features.Packet;
using Foundry.Modules.Improvement.Features.Suggestions;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Modules.Settings.Contracts;
using Foundry.Modules.Settings.Contracts.Queries;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Shared;

using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Improvement.Features.Measurements;

/// <summary>
/// Measures each merged suggestion: starts its after-window when the change took effect, and once the window ends
/// compares each cited entry over it and over a before-window of the same length ending where it starts.
/// </summary>
internal sealed class SuggestionMeasurement(
    DbContext dbContext,
    SuggestionUpdates updates,
    MetricsPacketBuilder packetBuilder,
    IRunCommitQueries runCommitQueries,
    ICommitAncestryQueries commitAncestryQueries,
    IGlobalSettingsQueries settingsQueries)
{
    // A provider that keeps failing past the window limit must not hold a suggestion in merged forever, but one
    // failure at the limit must not end the search for a run that carried the change in time either.
    private static readonly TimeSpan AncestryRetryGrace = TimeSpan.FromDays(1);

    private readonly Dictionary<(CommitSha Ancestor, CommitSha Descendant), bool> _containment = [];
    private readonly Dictionary<(DateTimeOffset From, DateTimeOffset To), IReadOnlyList<MetricEntry>> _windows = [];

    public async Task MeasureAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        List<Suggestion> merged = await dbContext.Set<Suggestion>()
            .Where(s => s.State == SuggestionState.Merged)
            .ToListAsync(cancellationToken);

        if (merged.Count == 0)
        {
            return;
        }

        FoundryRepositorySetting foundryRepository = await settingsQueries.GetFoundryRepositoryIdAsync(cancellationToken);

        foreach (Suggestion suggestion in merged)
        {
            if (suggestion.AfterWindowStart is null)
            {
                await TryStartAsync(suggestion, foundryRepository, now, cancellationToken);
            }

            if (suggestion.AfterWindowStart is { } start)
            {
                await TryMeasureAsync(suggestion, start, now, cancellationToken);
            }
        }

        await updates.SaveAsync(cancellationToken);
    }

    private async Task TryStartAsync(
        Suggestion suggestion,
        FoundryRepositorySetting foundryRepository,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        DateTimeOffset mergedAt = suggestion.MergedAt ?? suggestion.StateChangedAt;
        DateTimeOffset deadline = mergedAt + ImprovementThresholds.MeasurementWindow;
        bool searched = false;

        if (foundryRepository is FoundryRepositorySetting.Monitored monitored)
        {
            await MergeCommitReader.TryRecordAsync(suggestion, commitAncestryQueries, cancellationToken);

            if (suggestion.MergeCommit is { } mergeCommit)
            {
                StartSearch search = await FindStartAsync(
                    MonitoredRepositoryId.From(monitored.RepositoryId),
                    mergeCommit,
                    mergedAt,
                    now < deadline ? now : deadline,
                    cancellationToken);

                if (search is StartSearch.Found found)
                {
                    suggestion.StartAfterWindow(found.Start);
                    return;
                }

                searched = search is StartSearch.NoneYet;
            }
        }

        // An unset or removed Foundry repository, or a merge commit never read, can never start the window.
        bool concluded = searched || foundryRepository is not FoundryRepositorySetting.Monitored || suggestion.MergeCommit is null;

        if (now >= deadline && (concluded || now >= deadline + AncestryRetryGrace))
        {
            suggestion.MarkMeasured(Measurement.WithoutWindow, now);
        }
    }

    private async Task<StartSearch> FindStartAsync(
        MonitoredRepositoryId foundryRepositoryId,
        CommitSha mergeCommit,
        DateTimeOffset mergedAt,
        DateTimeOffset until,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<RunFoundryCommit> runs = await runCommitQueries.GetRunsCreatedBetweenAsync(
            mergedAt,
            until,
            cancellationToken);

        foreach (RunFoundryCommit run in runs)
        {
            if (!CommitSha.TryFrom(run.FoundryCommit, out CommitSha runCommit))
            {
                continue;
            }

            if (!_containment.TryGetValue((mergeCommit, runCommit), out bool contains))
            {
                Result<bool> compared = await commitAncestryQueries.IsAncestorAsync(
                    foundryRepositoryId,
                    mergeCommit,
                    runCommit,
                    cancellationToken);

                if (compared is not Result<bool>.Success { Value: bool isAncestor })
                {
                    return new StartSearch.Failed();
                }

                contains = isAncestor;
                _containment[(mergeCommit, runCommit)] = contains;
            }

            if (contains)
            {
                return new StartSearch.Found(run.CreatedAt);
            }
        }

        return new StartSearch.NoneYet();
    }

    private async Task TryMeasureAsync(
        Suggestion suggestion,
        DateTimeOffset start,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (now <= start)
        {
            return;
        }

        IReadOnlyList<EvidenceSnapshot> cited = suggestion.CitedEntries;
        DateTimeOffset limit = start + ImprovementThresholds.MeasurementWindow;
        IReadOnlyList<MetricEntry> soFar = await WindowAsync(start, now < limit ? now : limit, cancellationToken);

        List<WindowFigure> candidates = [.. cited
            .Select(c => FigureOf(c.EntryId, soFar))
            .Where(Measurement.IsCandidate)];

        if (Measurement.EndOf(start, now, candidates) is not { } end)
        {
            return;
        }

        IReadOnlyList<MetricEntry> after = await WindowAsync(start, end, cancellationToken);
        IReadOnlyList<MetricEntry> before = await WindowAsync(start - (end - start), start, cancellationToken);

        List<MeasuredEntry> entries = [.. cited.Select(c => MeasuredEntry.Compare(
            c.EntryId,
            c.Definition,
            FigureOf(c.EntryId, before),
            FigureOf(c.EntryId, after)))];

        suggestion.MarkMeasured(Measurement.Over(start, end, entries), now);
    }

    private static WindowFigure FigureOf(string entryId, IReadOnlyList<MetricEntry> window) =>
        MetricEntryId.Create(entryId) is Result<MetricEntryId>.Success { Value: { } id }
            ? WindowFigure.Of(id, window)
            : new WindowFigure(null, null, MetricDirection.None);

    private async Task<IReadOnlyList<MetricEntry>> WindowAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken)
    {
        if (_windows.TryGetValue((from, to), out IReadOnlyList<MetricEntry>? cached))
        {
            return cached;
        }

        // Callers pass a window that ends after it starts, so the builder never refuses it.
        IReadOnlyList<MetricEntry> entries = (await packetBuilder.RecomputeAsync(from, to, cancellationToken)).Match(
            onSuccess: e => e,
            onFailure: error => throw new InvalidOperationException(error.Message));

        _windows[(from, to)] = entries;
        return entries;
    }

    private abstract record StartSearch
    {
        public sealed record Found(DateTimeOffset Start) : StartSearch;

        public sealed record NoneYet : StartSearch;

        public sealed record Failed : StartSearch;
    }
}
