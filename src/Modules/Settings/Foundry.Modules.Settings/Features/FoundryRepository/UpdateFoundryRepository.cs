using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Settings.Contracts;
using Foundry.Modules.Settings.Domain.Entities;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Shared;
using Foundry.Shared.Infrastructure.Http;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Settings.Features.FoundryRepository;

internal static class UpdateFoundryRepository
{
    /// <summary>Chooses the monitored repository that holds Foundry's own source; a null id clears the choice.</summary>
    internal sealed record Command(Guid? RepositoryId) : ICommand<GlobalSettingsSummary>;

    internal sealed class Handler(
        DbContext dbContext,
        IWebhookIngressProbe ingressProbe,
        IDispatchPauseQueries dispatchPauseQueries,
        MonitoredRepositoryCheck monitoredRepositoryCheck)
        : ICommandHandler<Command, GlobalSettingsSummary>
    {
        public async Task<Result<GlobalSettingsSummary>> HandleAsync(
            Command command,
            CancellationToken cancellationToken)
        {
            GlobalSettings? settings = await dbContext.FindGlobalSettingsAsync(cancellationToken);

            if (settings is null)
            {
                return Result<GlobalSettingsSummary>.Fail(SettingsErrors.NotFound);
            }

            if (command.RepositoryId is { } repositoryId
                && !await monitoredRepositoryCheck.IsMonitoredAsync(repositoryId, cancellationToken))
            {
                return Result<GlobalSettingsSummary>.Fail(SettingsErrors.UnknownFoundryRepository(repositoryId));
            }

            if (settings.UpdateFoundryRepository(command.RepositoryId))
            {
                await dbContext.SaveChangesAsync(cancellationToken);
            }

            return await GlobalSettingsMapper.ToSummaryAsync(settings, dispatchPauseQueries, ingressProbe.Port, cancellationToken);
        }
    }

    internal static class Endpoint
    {
        private sealed record RequestBody(Guid? RepositoryId);

        public static void Map(RouteGroupBuilder group)
        {
            group.MapPut("/foundry-repository", static async (
                    RequestBody body,
                    ICommandHandler<Command, GlobalSettingsSummary> handler,
                    CancellationToken cancellationToken) =>
                {
                    Result<GlobalSettingsSummary> result = await handler.HandleAsync(new Command(body.RepositoryId), cancellationToken);

                    return result.Match<Results<Ok<GlobalSettingsSummary>, ProblemHttpResult>>(
                        summary => TypedResults.Ok(summary),
                        error => error.Code switch
                        {
                            SettingsErrors.NotFoundCode => error.ToProblem(StatusCodes.Status404NotFound),
                            _ => error.ToProblem(StatusCodes.Status400BadRequest),
                        });
                })
                .WithName("UpdateFoundryRepository")
                .WithSummary("Chooses the monitored repository that holds Foundry's own source, or clears the choice")
                .Produces<GlobalSettingsSummary>()
                .ProducesProblem(StatusCodes.Status404NotFound)
                .ProducesProblem(StatusCodes.Status400BadRequest);
        }
    }
}
