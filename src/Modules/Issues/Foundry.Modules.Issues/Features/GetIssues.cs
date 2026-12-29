using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Features.StateChanges;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Shared;
using Foundry.Shared.Infrastructure.Http;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;

namespace Foundry.Modules.Issues.Features;

internal static class GetIssues
{
    internal static class Endpoint
    {
        public static void Map(RouteGroupBuilder group)
        {
            group.MapGet("/", static async (
                    Guid? repositoryId,
                    string[]? states,
                    string? cursor,
                    int? limit,
                    string? search,
                    bool? merged,
                    IIssueQueries queries,
                    CancellationToken cancellationToken) =>
                {
                    MonitoredRepositoryId? repoId = repositoryId.HasValue
                        ? MonitoredRepositoryId.From(repositoryId.Value)
                        : null;

                    List<string> normalizedStates = NormalizeStates(states);
                    string? trimmedSearch = string.IsNullOrWhiteSpace(search) ? null : search.Trim();

                    if (normalizedStates.Count > 0)
                    {
                        List<string> unknownNames = normalizedStates
                            .Where(s => !IssueStateRegistry.IsKnownName(s))
                            .ToList();

                        if (unknownNames.Count > 0)
                        {
                            return IssueErrors.InvalidStates(unknownNames)
                                .ToProblem(StatusCodes.Status400BadRequest);
                        }

                        bool hasActive = normalizedStates.Any(IssueStateRegistry.Active.Contains);
                        bool hasResolved = normalizedStates.Any(IssueStateRegistry.Resolved.Contains);

                        if (hasActive && hasResolved)
                        {
                            return IssueErrors.MixedStates()
                                .ToProblem(StatusCodes.Status400BadRequest);
                        }

                        if (hasResolved)
                        {
                            if (trimmedSearch is { Length: > MaxSearchLength })
                            {
                                return IssueErrors.InvalidSearch(MaxSearchLength)
                                    .ToProblem(StatusCodes.Status400BadRequest);
                            }

                            return await HandleResolvedAsync(
                                new ResolvedIssueFilter(repoId, normalizedStates, trimmedSearch, merged),
                                cursor,
                                limit,
                                queries,
                                cancellationToken);
                        }
                    }

                    if (trimmedSearch is not null || merged.HasValue)
                    {
                        return IssueErrors.FiltersRequireResolvedStates()
                            .ToProblem(StatusCodes.Status400BadRequest);
                    }

                    IReadOnlyList<IssueSummary> summaries = await queries.GetActiveIssueSummariesAsync(
                        repoId,
                        normalizedStates.Count > 0 ? normalizedStates : null,
                        cancellationToken);

                    return (Results<Ok<PagedIssues>, ProblemHttpResult>)TypedResults.Ok(
                        new PagedIssues(summaries, null));
                })
                .WithName("GetIssues")
                .WithSummary("Gets issue summaries, optionally filtered by repository and state")
                .Produces<PagedIssues>()
                .ProducesProblem(StatusCodes.Status400BadRequest);
        }

        private static async Task<Results<Ok<PagedIssues>, ProblemHttpResult>> HandleResolvedAsync(
            ResolvedIssueFilter filter,
            string? cursor,
            int? limit,
            IIssueQueries queries,
            CancellationToken cancellationToken)
        {
            if (cursor is not null)
            {
                Result<(DateTimeOffset DetectedAt, IssueId Id)> decoded = IssueCursor.Decode(cursor);
                if (decoded.IsFailure)
                {
                    return IssueErrors.InvalidCursor()
                        .ToProblem(StatusCodes.Status400BadRequest);
                }
            }

            PagedIssues paged = await queries.GetResolvedIssueSummariesAsync(
                filter,
                cursor,
                limit ?? 0,
                cancellationToken);

            return TypedResults.Ok(paged);
        }

        private const int MaxSearchLength = 200;
        private const int MaxStateTokenLength = 64;
        private const int MaxStateTokenCount = 50;

        private static List<string> NormalizeStates(string[]? states)
        {
            if (states is null || states.Length == 0)
            {
                return [];
            }

            return states
                .Take(MaxStateTokenCount)
                .SelectMany(s => s.Split(','))
                .Select(s => s.Trim().ToLowerInvariant())
                .Where(s => s.Length > 0 && s.Length <= MaxStateTokenLength)
                .Take(MaxStateTokenCount)
                .Distinct(StringComparer.Ordinal)
                .ToList();
        }
    }
}
