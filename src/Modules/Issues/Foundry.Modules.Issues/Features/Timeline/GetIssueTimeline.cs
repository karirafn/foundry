using Foundry.Modules.Issues.Contracts;
using Foundry.Shared;
using Foundry.Shared.Infrastructure.Http;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;

namespace Foundry.Modules.Issues.Features.Timeline;

internal static class GetIssueTimeline
{
    internal static class Endpoint
    {
        public static void Map(RouteGroupBuilder group)
        {
            group.MapGet("/{id:guid}/timeline", static async (
                    Guid id,
                    IssueTimelineQueries queries,
                    CancellationToken cancellationToken) =>
                {
                    Result<IssueTimeline> result = await queries.GetIssueTimelineAsync(
                        IssueId.From(id),
                        cancellationToken);

                    return result.Match<Results<Ok<IssueTimeline>, ProblemHttpResult>>(
                        timeline => TypedResults.Ok(timeline),
                        error => error.ToProblem(StatusCodes.Status404NotFound));
                })
                .WithName("GetIssueTimeline")
                .WithSummary("Gets an issue's Timeline: its history folded into rounds and entries, with time per bucket")
                .Produces<IssueTimeline>()
                .ProducesProblem(StatusCodes.Status404NotFound);
        }
    }
}
