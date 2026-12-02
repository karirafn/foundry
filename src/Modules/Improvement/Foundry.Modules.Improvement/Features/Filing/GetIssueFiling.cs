using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.Filing;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Shared.Infrastructure.Http;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Improvement.Features.Filing;

/// <summary>
/// Where a suggestion's latest filing request stands: <c>requested</c>, <c>filed</c>, <c>filed_without_trigger_label</c>
/// with a message saying to add the label, or <c>failed</c> with the provider's reason.
/// </summary>
internal sealed record IssueFilingResponse(
    string Status,
    int? IssueNumber,
    string? IssueUrl,
    string? Message,
    string? Reason);

internal static class GetIssueFiling
{
    public const string AddTriggerLabelMessage = "Add the foundry label to the issue so Foundry picks it up";

    public static IssueFilingResponse? Describe(Suggestion suggestion) =>
        suggestion.FilingStatus is not { } status
            ? null
            : new IssueFilingResponse(
                FilingStatusTokens.Table.ToToken(status),
                suggestion.FiledIssueNumber,
                suggestion.FiledIssueUrl,
                status == FilingStatus.FiledWithoutTriggerLabel ? AddTriggerLabelMessage : null,
                suggestion.FilingFailureReason);

    public static void Map(IEndpointRouteBuilder routes)
    {
        routes.MapGet("/api/suggestions/{id:guid}/issue", static async Task<Results<Ok<IssueFilingResponse>, ProblemHttpResult>> (
                Guid id,
                DbContext dbContext,
                CancellationToken cancellationToken) =>
            {
                SuggestionId suggestionId = SuggestionId.From(id);
                Suggestion? suggestion = await dbContext.Set<Suggestion>()
                    .AsNoTracking()
                    .SingleOrDefaultAsync(s => s.Id == suggestionId, cancellationToken);

                if (suggestion is null)
                {
                    return SuggestionFilingErrors.NotFound.ToProblem(StatusCodes.Status404NotFound);
                }

                return Describe(suggestion) is { } response
                    ? TypedResults.Ok(response)
                    : SuggestionFilingErrors.NotRequested.ToProblem(StatusCodes.Status404NotFound);
            })
            .WithTags("Suggestions")
            .WithName("GetSuggestionIssueFiling")
            .WithSummary("Returns where the suggestion's latest request to file an issue stands")
            .Produces<IssueFilingResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound);
    }
}
