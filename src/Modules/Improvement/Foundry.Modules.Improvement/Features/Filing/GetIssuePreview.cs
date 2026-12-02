using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.Filing;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Shared;
using Foundry.Shared.Infrastructure.Http;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Improvement.Features.Filing;

/// <summary>
/// Composes the issue an open suggestion would be filed as (<see cref="IssueComposer"/>), for the operator to read and
/// edit before filing. Refused while the suggestion is not open or its filing repository is refused.
/// </summary>
internal static class GetIssuePreview
{
    internal sealed record Query(Guid SuggestionId) : IQuery<Response>;

    internal sealed record Response(string Title, string Body);

    internal sealed class Handler(
        DbContext dbContext,
        FilingTargetResolver targetResolver,
        IMonitoredRepositoryListQueries repositoryListQueries) : IQueryHandler<Query, Response>
    {
        public async Task<Result<Response>> HandleAsync(Query query, CancellationToken cancellationToken)
        {
            SuggestionId id = SuggestionId.From(query.SuggestionId);
            Suggestion? suggestion = await dbContext.Set<Suggestion>()
                .AsNoTracking()
                .SingleOrDefaultAsync(s => s.Id == id, cancellationToken);

            if (suggestion is null)
            {
                return Result<Response>.Fail(SuggestionFilingErrors.NotFound);
            }

            if (suggestion.State != SuggestionState.Open)
            {
                return Result<Response>.Fail(SuggestionFilingErrors.NotOpen(SuggestionStateTokens.Table.ToToken(suggestion.State)));
            }

            Result<MonitoredRepositoryId> resolved = await targetResolver.ResolveAsync(suggestion.Target, cancellationToken);

            if (resolved is Result<MonitoredRepositoryId>.Failure refused)
            {
                return Result<Response>.Fail(refused.Error);
            }

            MonitoredRepositoryId repositoryId = ((Result<MonitoredRepositoryId>.Success)resolved).Value;

            IReadOnlyList<MonitoredRepositoryListing> repositories =
                await repositoryListQueries.GetRepositoriesIncludingRemovedAsync(cancellationToken);
            List<string> otherSlugs = [.. repositories.Where(r => r.Id != repositoryId).Select(r => r.Slug)];

            return IssueComposer.Compose(suggestion, otherSlugs) switch
            {
                Result<IssueText>.Success { Value: var text } => new Response(text.Title, text.Body),
                Result<IssueText>.Failure failure => Result<Response>.Fail(failure.Error),
                _ => throw new System.Diagnostics.UnreachableException(),
            };
        }
    }

    public static void Map(IEndpointRouteBuilder routes)
    {
        routes.MapGet("/api/suggestions/{id:guid}/issue-preview", static async (
                Guid id,
                IQueryHandler<Query, Response> handler,
                CancellationToken cancellationToken) =>
            {
                Result<Response> result = await handler.HandleAsync(new Query(id), cancellationToken);

                return result.Match<Results<Ok<Response>, ProblemHttpResult>>(
                    response => TypedResults.Ok(response),
                    error => error.ToProblem(SuggestionFilingErrors.StatusCodeOf(error)));
            })
            .WithTags("Suggestions")
            .WithName("GetSuggestionIssuePreview")
            .WithSummary("Composes the issue an open suggestion would be filed as, from its validated fields only")
            .Produces<Response>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
    }
}
