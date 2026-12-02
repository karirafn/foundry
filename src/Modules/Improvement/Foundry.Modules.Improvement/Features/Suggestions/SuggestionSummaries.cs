using Foundry.Modules.Improvement.Contracts;
using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;

namespace Foundry.Modules.Improvement.Features.Suggestions;

/// <summary>Describes suggestions as the list shows them, naming each target repository by its slug.</summary>
internal sealed class SuggestionSummaries(IMonitoredRepositoryListQueries repositoryListQueries)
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

        return [.. suggestions.Select(s => Describe(s, slugs))];
    }

    public async Task<SuggestionSummary> DescribeAsync(Suggestion suggestion, CancellationToken cancellationToken) =>
        (await DescribeAsync([suggestion], cancellationToken))[0];

    private static SuggestionSummary Describe(Suggestion suggestion, Dictionary<MonitoredRepositoryId, string> slugs) =>
        new(
            suggestion.Id.Value,
            suggestion.Title.Value,
            SuggestionStateTokens.Table.ToToken(suggestion.State),
            StateReasonOf(suggestion),
            suggestion.StateChangedAt,
            suggestion.TargetRepositoryId?.Value,
            TargetNameOf(suggestion.TargetRepositoryId, slugs),
            SuggestionTypeTokens.Table.ToToken(suggestion.Type),
            suggestion.Benefit.Value,
            EffortTokens.Table.ToToken(suggestion.Effort),
            ConfidenceTokens.Table.ToToken(suggestion.Confidence),
            suggestion.SightingCount,
            suggestion.ReRaised,
            suggestion.CreatedAt);

    private static string StateReasonOf(Suggestion suggestion) =>
        suggestion.StateHistory
            .Where(c => c.To == suggestion.State)
            .OrderBy(c => c.ChangedAt)
            .ThenBy(c => c.Id)
            .LastOrDefault()?.Reason ?? string.Empty;

    private static string TargetNameOf(MonitoredRepositoryId? repositoryId, Dictionary<MonitoredRepositoryId, string> slugs) =>
        repositoryId is not { } id ? FoundryTargetName
            : slugs.TryGetValue(id, out string? slug) ? slug
            : UnknownTargetName;
}
