using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Commands;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Shared;
using Foundry.Shared.Infrastructure;
using Foundry.Shared.Infrastructure.Http;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Issues.Features;

/// <summary>
/// Runs Foundry's checks of a review issue's verified head once more after they could not run (ADR 0146). The issue
/// stays in review: a pass on the run is read by the review pass and returns the issue to the checks gate (ADR 0108).
/// </summary>
internal static class RunChecksAgain
{
    internal sealed record Command(IssueId IssueId) : ICommand<IssueDetail>;

    internal sealed class Handler(
        DbContext db,
        IChecksRunQueries checksRunQueries,
        IChecksRunner checksRunner,
        IIssueQueries issueQueries)
        : ICommandHandler<Command, IssueDetail>
    {
        public async Task<Result<IssueDetail>> HandleAsync(
            Command command,
            CancellationToken cancellationToken)
        {
            Issue? issue = await db.Set<Issue>()
                .AsNoTracking()
                .FirstOrDefaultAsync(i => i.Id == command.IssueId, cancellationToken);

            if (issue is null)
            {
                return Result<IssueDetail>.Fail(IssueErrors.NotFound(command.IssueId));
            }

            if (issue is not ReviewIssue
                {
                    ChecksOutcome: ChecksOutcome.InfrastructureFailed,
                    VerifiedHeadSha: { } verifiedHead,
                } review)
            {
                return Result<IssueDetail>.Fail(IssueErrors.WrongState(command.IssueId, "review"));
            }

            ChecksRunSnapshot? run = await checksRunQueries.FindAsync(
                review.MonitoredRepositoryId,
                verifiedHead,
                cancellationToken);

            if (run is null)
            {
                return Result<IssueDetail>.Fail(IssueErrors.WrongState(command.IssueId, "review"));
            }

            ChecksRunAgainOutcome outcome = await checksRunner.RunAgainAsync(run.Id, cancellationToken);

            return outcome switch
            {
                ChecksRunAgainOutcome.Queued => await issueQueries.GetIssueDetailAsync(command.IssueId, cancellationToken),
                ChecksRunAgainOutcome.NotFound => Result<IssueDetail>.Fail(IssueErrors.ChecksRunNotFound(command.IssueId)),
                ChecksRunAgainOutcome.NotCouldNotRun => Result<IssueDetail>.Fail(IssueErrors.ChecksRunNotRerunnable(command.IssueId)),
                _ => throw new InvalidOperationException($"Unknown run-again outcome {outcome}."),
            };
        }
    }

    internal static class Endpoint
    {
        public static void Map(RouteGroupBuilder group)
        {
            group.MapPost("/{id:guid}/run-checks-again", static async (
                    Guid id,
                    ICommandHandler<Command, IssueDetail> handler,
                    CancellationToken cancellationToken) =>
                {
                    IssueId issueId = IssueId.From(id);
                    Result<IssueDetail> result = await handler.HandleAsync(new Command(issueId), cancellationToken);

                    return result.Match<Results<Ok<IssueDetail>, ProblemHttpResult>>(
                        detail => TypedResults.Ok(detail),
                        error => error.Code switch
                        {
                            IssueErrors.NotFoundCode => error.ToProblem(StatusCodes.Status404NotFound),
                            IssueErrors.ChecksRunNotFoundCode => error.ToProblem(StatusCodes.Status404NotFound),
                            IssueErrors.WrongStateCode => error.ToProblem(StatusCodes.Status409Conflict),
                            IssueErrors.ChecksRunNotRerunnableCode => error.ToProblem(StatusCodes.Status409Conflict),
                            _ => TypedResults.Problem(title: "An unexpected error occurred.", statusCode: StatusCodes.Status500InternalServerError),
                        });
                })
                .WithName("RunChecksAgain")
                .WithSummary("Runs Foundry's checks of a review issue's verified head again after they could not run")
                .Produces<IssueDetail>(StatusCodes.Status200OK)
                .ProducesProblem(StatusCodes.Status404NotFound)
                .ProducesProblem(StatusCodes.Status409Conflict)
                .ProducesProblem(StatusCodes.Status500InternalServerError);
        }
    }
}
