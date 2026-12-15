using Foundry.Modules.Improvement.Contracts;
using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.Filing;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Improvement.Features.Suggestions;
using Foundry.Shared;
using Foundry.Shared.Infrastructure.Http;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Improvement.Features.Vetting;

/// <summary>The operator retries a suggestion's vetting with a fresh attempt budget; any state but vetting is refused with 409.</summary>
internal static class RetryVetting
{
    internal sealed record Command(Guid SuggestionId) : ICommand<SuggestionSummary>;

    internal sealed class Handler(
        DbContext dbContext,
        SuggestionUpdates updates,
        SuggestionSummaries summaries,
        IIntegrationEventDispatcher integrationEventDispatcher) : ICommandHandler<Command, SuggestionSummary>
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

            if (!suggestion.RetryVetting())
            {
                return Result<SuggestionSummary>.Fail(
                    SuggestionErrors.NotVetting(SuggestionStateTokens.Table.ToToken(suggestion.State)));
            }

            await integrationEventDispatcher.DispatchAsync(suggestion.IntegrationEvents, cancellationToken);
            suggestion.ClearIntegrationEvents();
            await updates.SaveAsync(cancellationToken);
            return await summaries.DescribeAsync(suggestion, cancellationToken);
        }
    }

    public static void Map(IEndpointRouteBuilder routes)
    {
        routes.MapPost("/api/suggestions/{id:guid}/vetting/retry", static async Task<Results<Ok<SuggestionSummary>, ProblemHttpResult>> (
                Guid id,
                ICommandHandler<Command, SuggestionSummary> handler,
                CancellationToken cancellationToken) =>
            {
                Result<SuggestionSummary> result = await handler.HandleAsync(new Command(id), cancellationToken);

                return result.Match<Results<Ok<SuggestionSummary>, ProblemHttpResult>>(
                    summary => TypedResults.Ok(summary),
                    error => error.ToProblem(SuggestionErrors.StatusCodeOf(error)));
            })
            .WithTags("Suggestions")
            .WithName("RetrySuggestionVetting")
            .WithSummary("Retries vetting a suggestion with a fresh attempt budget, keeping its round; 409 when it is not in vetting")
            .Produces<SuggestionSummary>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
    }
}
