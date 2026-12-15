using Foundry.Modules.Improvement.Contracts;
using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.Filing;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Shared;
using Foundry.Shared.Infrastructure.Http;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Improvement.Features.Suggestions;

/// <summary>The operator dismisses an open suggestion, or one in vetting, with a reason; any other state is refused with 409.</summary>
internal static class DismissSuggestion
{
    internal sealed record Command(Guid SuggestionId, DismissalReason Reason) : ICommand<SuggestionSummary>;

    internal sealed record Request(string? Reason);

    internal sealed class Handler(
        DbContext dbContext,
        SuggestionUpdates updates,
        SuggestionSummaries summaries,
        TimeProvider timeProvider) : ICommandHandler<Command, SuggestionSummary>
    {
        public async Task<Result<SuggestionSummary>> HandleAsync(Command command, CancellationToken cancellationToken)
        {
            SuggestionId id = SuggestionId.From(command.SuggestionId);
            Suggestion? suggestion = await dbContext.Set<Suggestion>()
                .SingleOrDefaultAsync(s => s.Id == id, cancellationToken);

            if (suggestion is null)
            {
                return Result<SuggestionSummary>.Fail(SuggestionFilingErrors.NotFound);
            }

            if (!suggestion.Dismiss(command.Reason.Text, timeProvider.GetUtcNow()))
            {
                return Result<SuggestionSummary>.Fail(
                    SuggestionErrors.NotDismissable(SuggestionStateTokens.Table.ToToken(suggestion.State)));
            }

            await updates.SaveAsync(cancellationToken);
            return await summaries.DescribeAsync(suggestion, cancellationToken);
        }
    }

    public static void Map(IEndpointRouteBuilder routes)
    {
        routes.MapPost("/api/suggestions/{id:guid}/dismiss", static async Task<Results<Ok<SuggestionSummary>, ProblemHttpResult>> (
                Guid id,
                Request request,
                ICommandHandler<Command, SuggestionSummary> handler,
                CancellationToken cancellationToken) =>
            {
                Result<DismissalReason> parsed = DismissalReason.Create(request.Reason);

                if (parsed is Result<DismissalReason>.Failure invalid)
                {
                    return invalid.Error.ToProblem(StatusCodes.Status400BadRequest);
                }

                DismissalReason reason = ((Result<DismissalReason>.Success)parsed).Value;
                Result<SuggestionSummary> result = await handler.HandleAsync(new Command(id, reason), cancellationToken);

                return result.Match<Results<Ok<SuggestionSummary>, ProblemHttpResult>>(
                    summary => TypedResults.Ok(summary),
                    error => error.ToProblem(SuggestionErrors.StatusCodeOf(error)));
            })
            .WithTags("Suggestions")
            .WithName("DismissSuggestion")
            .WithSummary("Dismisses an open suggestion, or one in vetting, with a reason of 1 to 300 characters; 409 in any other state")
            .Produces<SuggestionSummary>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
    }
}
