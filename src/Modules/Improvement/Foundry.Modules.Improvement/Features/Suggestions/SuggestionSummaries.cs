using Foundry.Modules.Improvement.Contracts;
using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.Postmortems;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;

using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Improvement.Features.Suggestions;

/// <summary>
/// Describes suggestions as the list and the live update show them, naming each target repository by its slug and each
/// suggestion's origin by its earliest sighting, with the issue a <c>postmortem</c> origin examined.
/// </summary>
internal sealed class SuggestionSummaries(
    IMonitoredRepositoryListQueries repositoryListQueries,
    DbContext dbContext,
    IFinishedIssueQueries finishedIssueQueries)
{
    public const string FoundryTargetName = "Foundry";
    public const string UnknownTargetName = "unknown repository";

    public async Task<IReadOnlyList<SuggestionSummary>> DescribeAsync(
        IReadOnlyList<Suggestion> suggestions,
        CancellationToken cancellationToken)
    {
        if (suggestions.Count == 0)
        {
            return [];
        }

        // Removed repositories are included: a suggestion keeps naming the repository it was raised for.
        IReadOnlyList<MonitoredRepositoryListing> repositories =
            await repositoryListQueries.GetRepositoriesIncludingRemovedAsync(cancellationToken);
        Dictionary<MonitoredRepositoryId, string> slugs = repositories.ToDictionary(r => r.Id, r => r.Slug);

        Dictionary<SuggestionId, Sighting> origins = suggestions.ToDictionary(s => s.Id, OriginOf);
        Dictionary<Guid, int> issueNumbers = await PostmortemIssueNumbersAsync(origins.Values, cancellationToken);

        return [.. suggestions.Select(s => Describe(s, slugs, origins[s.Id], issueNumbers))];
    }

    public async Task<SuggestionSummary> DescribeAsync(Suggestion suggestion, CancellationToken cancellationToken) =>
        (await DescribeAsync([suggestion], cancellationToken))[0];

    // Every suggestion has a counted sighting: Suggestion.Raise records one.
    private static Sighting OriginOf(Suggestion suggestion) =>
        suggestion.Sightings.OrderBy(s => s.RecordedAt).ThenBy(s => s.Id).First();

    // Maps each postmortem run among the origins to the number of the issue it examined, resolving each issue once.
    private async Task<Dictionary<Guid, int>> PostmortemIssueNumbersAsync(
        IEnumerable<Sighting> origins,
        CancellationToken cancellationToken)
    {
        List<Guid?> runIds = [.. origins
            .Where(o => o.Role == ImprovementRole.Postmortem && o.WorkerRunId is not null)
            .Select(o => o.WorkerRunId)
            .Distinct()];

        if (runIds.Count == 0)
        {
            return [];
        }

        List<PostmortemIssue> issueIdsByRun = await dbContext.Set<Postmortem>()
            .AsNoTracking()
            .Where(p => runIds.Contains(p.WorkerRunId))
            .Select(p => new PostmortemIssue(p.WorkerRunId!.Value, p.IssueId))
            .ToListAsync(cancellationToken);

        Dictionary<Guid, int> numbersByIssue = [];

        foreach (Guid issueId in issueIdsByRun.Select(p => p.IssueId).Distinct())
        {
            if (await finishedIssueQueries.GetFinishedIssueAsync(IssueId.From(issueId), cancellationToken) is { } issue)
            {
                numbersByIssue[issueId] = issue.IssueNumber;
            }
        }

        return issueIdsByRun
            .Where(p => numbersByIssue.ContainsKey(p.IssueId))
            .DistinctBy(p => p.RunId)
            .ToDictionary(p => p.RunId, p => numbersByIssue[p.IssueId]);
    }

    private static SuggestionSummary Describe(
        Suggestion suggestion,
        Dictionary<MonitoredRepositoryId, string> slugs,
        Sighting origin,
        Dictionary<Guid, int> issueNumbers)
    {
        SuggestionStateChange? stateChange = CurrentStateChangeOf(suggestion);

        return new(
            suggestion.Id.Value,
            suggestion.Title.Value,
            SuggestionStateTokens.Table.ToToken(suggestion.State),
            stateChange?.Reason ?? string.Empty,
            stateChange?.WorkerRunId,
            suggestion.StateChangedAt,
            suggestion.TargetRepositoryId?.Value,
            TargetNameOf(suggestion.TargetRepositoryId, slugs),
            SuggestionTypeTokens.Table.ToToken(suggestion.Type),
            suggestion.Benefit.Value,
            EffortTokens.Table.ToToken(suggestion.Effort),
            ConfidenceTokens.Table.ToToken(suggestion.Confidence),
            suggestion.SightingCount,
            suggestion.ReRaised,
            suggestion.CreatedAt,
            suggestion.Summary.Value,
            new SuggestionOrigin(
                ImprovementRoleTokens.Table.ToToken(origin.Role),
                origin.RecordedAt,
                origin.WorkerRunId,
                origin.Role == ImprovementRole.Postmortem
                    && origin.WorkerRunId is { } runId
                    && issueNumbers.TryGetValue(runId, out int issueNumber)
                    ? issueNumber
                    : null),
            suggestion.State == SuggestionState.Vetting ? suggestion.VettingFailureReason : null,
            [.. suggestion.Versions
                .OrderBy(v => v.Round)
                .Select(v => new SuggestionVersionSummary(
                    v.Round,
                    v.Title.Value,
                    v.Summary.Value,
                    v.VetterReason,
                    v.VettingRunId,
                    v.CreatedAt))]);
    }

    private static SuggestionStateChange? CurrentStateChangeOf(Suggestion suggestion) =>
        suggestion.StateHistory
            .Where(c => c.To == suggestion.State)
            .OrderBy(c => c.ChangedAt)
            .ThenBy(c => c.Id)
            .LastOrDefault();

    private static string TargetNameOf(MonitoredRepositoryId? repositoryId, Dictionary<MonitoredRepositoryId, string> slugs) =>
        repositoryId is not { } id ? FoundryTargetName
            : slugs.TryGetValue(id, out string? slug) ? slug
            : UnknownTargetName;

    private sealed record PostmortemIssue(Guid RunId, Guid IssueId);
}
