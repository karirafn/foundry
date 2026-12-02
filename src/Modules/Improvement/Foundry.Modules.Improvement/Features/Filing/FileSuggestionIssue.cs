using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.Filing;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Improvement.Features.Suggestions;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Shared;
using Foundry.Shared.Infrastructure.Http;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Improvement.Features.Filing;

/// <summary>
/// Files an open suggestion as an issue with the title and body the operator submitted: the operator's edit is trusted
/// (ADR 0134). Records the request and raises <c>SuggestionIssueRequested</c> in one save; Monitoring files the issue.
/// </summary>
internal static class FileSuggestionIssue
{
    internal sealed record Command(Guid SuggestionId, IssueText Text) : ICommand<Response>;

    internal sealed record Response(Guid SuggestionId, string Status);

    internal sealed record Request(string? Title, string? Body);

    internal sealed class Handler(
        DbContext dbContext,
        FilingTargetResolver targetResolver,
        SuggestionUpdates updates,
        IIntegrationEventDispatcher integrationEventDispatcher,
        TimeProvider timeProvider) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> HandleAsync(Command command, CancellationToken cancellationToken)
        {
            SuggestionId id = SuggestionId.From(command.SuggestionId);
            Suggestion? suggestion = await dbContext.Set<Suggestion>()
                .SingleOrDefaultAsync(s => s.Id == id, cancellationToken);

            if (suggestion is null)
            {
                return Result<Response>.Fail(SuggestionFilingErrors.NotFound);
            }

            Result<MonitoredRepositoryId> resolved = await targetResolver.ResolveAsync(suggestion.Target, cancellationToken);

            if (resolved is Result<MonitoredRepositoryId>.Failure refused)
            {
                return Result<Response>.Fail(refused.Error);
            }

            MonitoredRepositoryId repositoryId = ((Result<MonitoredRepositoryId>.Success)resolved).Value;

            if (suggestion.RequestIssue(command.Text, repositoryId, timeProvider.GetUtcNow()) is Result.Failure failure)
            {
                return Result<Response>.Fail(failure.Error);
            }

            await integrationEventDispatcher.DispatchAsync(suggestion.IntegrationEvents, cancellationToken);
            suggestion.ClearIntegrationEvents();
            await updates.SaveAsync(cancellationToken);

            return new Response(id.Value, FilingStatusTokens.Table.ToToken(FilingStatus.Requested));
        }
    }

    public static void Map(IEndpointRouteBuilder routes)
    {
        routes.MapPost("/api/suggestions/{id:guid}/issue", static async (
                Guid id,
                Request request,
                ICommandHandler<Command, Response> handler,
                CancellationToken cancellationToken) =>
            {
                Result<IssueText> parsed = IssueText.Create(request.Title, request.Body);

                if (parsed is Result<IssueText>.Failure invalid)
                {
                    return (Results<Accepted<Response>, ProblemHttpResult>)invalid.Error.ToProblem(StatusCodes.Status400BadRequest);
                }

                IssueText text = ((Result<IssueText>.Success)parsed).Value;
                Result<Response> result = await handler.HandleAsync(new Command(id, text), cancellationToken);

                return result.Match<Results<Accepted<Response>, ProblemHttpResult>>(
                    response => TypedResults.Accepted($"/api/suggestions/{id}/issue", response),
                    error => error.ToProblem(SuggestionFilingErrors.StatusCodeOf(error)));
            })
            .WithTags("Suggestions")
            .WithName("FileSuggestionIssue")
            .WithSummary("Files an open suggestion as an issue with the submitted title and body; 409 while a request is pending or the target is refused")
            .Produces<Response>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
    }
}
