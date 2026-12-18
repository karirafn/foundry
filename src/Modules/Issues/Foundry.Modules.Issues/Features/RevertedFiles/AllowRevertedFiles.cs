using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Contracts.Events;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Shared;
using Foundry.Shared.Infrastructure.Http;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Issues.Features.RevertedFiles;

/// <summary>
/// Allow reverted files: a person asks Foundry to restore files the Diff gate reverted on a <c>review</c> issue, against
/// the verified head they saw. The request names paths only; Workers resolves the bytes from its run records and
/// restores them through the Publisher. The request crosses into Workers through the outbox.
/// </summary>
internal static class AllowRevertedFiles
{
    internal const string PathsRequiredCode = "AllowRevertedFiles.PathsRequired";
    internal const string HeadShaRequiredCode = "AllowRevertedFiles.HeadShaRequired";
    internal const string PathNotOfferedCode = "AllowRevertedFiles.PathNotOffered";

    internal sealed record Command(IssueId IssueId, IReadOnlyList<string> Paths, string HeadSha) : ICommand<bool>;

    internal sealed class Validator : ICommandValidator<Command>
    {
        public Result Validate(Command command)
        {
            if (command.Paths.Count == 0)
            {
                return new Error(PathsRequiredCode, "Name at least one reverted file to allow.");
            }

            if (string.IsNullOrWhiteSpace(command.HeadSha))
            {
                return new Error(HeadShaRequiredCode, "Name the head the files were allowed against.");
            }

            return Result.Ok();
        }
    }

    internal sealed class Handler(
        DbContext db,
        IRevertedFileRestoreQueries restoreQueries,
        IIntegrationEventDispatcher integrationEventDispatcher) : ICommandHandler<Command, bool>
    {
        public async Task<Result<bool>> HandleAsync(Command command, CancellationToken cancellationToken)
        {
            Issue? issue = await db.Set<Issue>()
                .AsNoTracking()
                .FirstOrDefaultAsync(i => i.Id == command.IssueId, cancellationToken);

            if (issue is null)
            {
                return Result<bool>.Fail(IssueErrors.NotFound(command.IssueId));
            }

            if (issue is not ReviewIssue review)
            {
                return Result<bool>.Fail(IssueErrors.WrongState(command.IssueId, "review"));
            }

            // A null verified head never matches, as ReviseForConflict treats it.
            if (review.VerifiedHeadSha is not { } verifiedHead
                || !string.Equals(verifiedHead, command.HeadSha, StringComparison.Ordinal))
            {
                return Result<bool>.Fail(IssueErrors.StaleHead(command.IssueId, command.HeadSha));
            }

            RevertedFileRestoreStatus status = await restoreQueries.GetAsync(
                review.MonitoredRepositoryId,
                review.IssueNumber,
                cancellationToken);
            if (status is RevertedFileRestoreStatus.Pending)
            {
                return Result<bool>.Fail(IssueErrors.RestorePending(command.IssueId));
            }

            IReadOnlyList<RevertedFileOffer> offers = await RevertedFileOffers.OfAsync(review, restoreQueries, cancellationToken);
            HashSet<string> offered = [.. offers.Select(offer => offer.Path)];
            List<string> paths = [.. command.Paths.Distinct(StringComparer.Ordinal)];
            if (paths.FirstOrDefault(path => !offered.Contains(path)) is { } notOffered)
            {
                return Result<bool>.Fail(new Error(PathNotOfferedCode, $"Issue '{command.IssueId.Value}' does not offer '{notOffered}' to allow."));
            }

            await integrationEventDispatcher.DispatchAsync(
                [new AllowRevertedFilesRequested(review.MonitoredRepositoryId, review.IssueNumber, review.BranchName, verifiedHead, paths)],
                cancellationToken);

            // No state changes; the save harvests the enqueued event into the outbox.
            await db.SaveChangesAsync(cancellationToken);

            return true;
        }
    }

    internal static class Endpoint
    {
        /// <param name="Paths">Required; nullable only so a missing field is a 400 with a clear message.</param>
        /// <param name="HeadSha">Required; nullable only so a missing field is a 400 with a clear message.</param>
        internal sealed record RequestBody(IReadOnlyList<string>? Paths, string? HeadSha);

        public static void Map(RouteGroupBuilder group)
        {
            group.MapPost("/{id:guid}/allow-reverted-files", static async (
                    Guid id,
                    RequestBody body,
                    ICommandHandler<Command, bool> handler,
                    CancellationToken cancellationToken) =>
                {
                    Command command = new(IssueId.From(id), body.Paths ?? [], body.HeadSha ?? string.Empty);
                    Result<bool> result = await handler.HandleAsync(command, cancellationToken);

                    return result.Match<Results<Accepted, ProblemHttpResult>>(
                        _ => TypedResults.Accepted(new Uri($"/api/issues/{id}", UriKind.Relative)),
                        error => error.Code switch
                        {
                            IssueErrors.NotFoundCode => error.ToProblem(StatusCodes.Status404NotFound),
                            IssueErrors.WrongStateCode => error.ToProblem(StatusCodes.Status409Conflict),
                            IssueErrors.StaleHeadCode => error.ToProblem(StatusCodes.Status409Conflict),
                            IssueErrors.RestorePendingCode => error.ToProblem(StatusCodes.Status409Conflict),
                            PathsRequiredCode or HeadShaRequiredCode or PathNotOfferedCode =>
                                error.ToProblem(StatusCodes.Status400BadRequest),
                            _ => TypedResults.Problem(
                                title: "An unexpected error occurred.",
                                statusCode: StatusCodes.Status500InternalServerError),
                        });
                })
                .WithName("AllowRevertedFiles")
                .WithSummary("Asks Foundry to restore files the Diff gate reverted on a review issue")
                .Produces(StatusCodes.Status202Accepted)
                .ProducesProblem(StatusCodes.Status400BadRequest)
                .ProducesProblem(StatusCodes.Status404NotFound)
                .ProducesProblem(StatusCodes.Status409Conflict)
                .ProducesProblem(StatusCodes.Status500InternalServerError);
        }
    }
}
