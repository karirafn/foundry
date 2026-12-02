using Foundry.Modules.Improvement.Contracts.Queries;
using Foundry.Modules.Improvement.Features.Intake;
using Foundry.Modules.Improvement.Features.Packet;
using Foundry.Modules.Improvement.Features.Postmortems;
using Foundry.Modules.Improvement.Features.Retrospectives;
using Foundry.Modules.Issues.Contracts.Events;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared.Infrastructure;

using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Foundry.Modules.Improvement;

public static class ImprovementModule
{
    public static IServiceCollection AddImprovementModule(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<VerdictIntake>();
        services.AddScoped<MetricsPacketBuilder>();
        services.AddHostedService<PacketRetentionService>();
        services.AddIntegrationEventHandler<IssueFinished, IssueFinishedHandler>();
        services.AddIntegrationEventHandler<PostmortemRunCompleted, PostmortemRunCompletedHandler>();

        services.AddScoped<AuditInputBuilder>();
        services.AddScoped<IRetrospectiveInputQueries, RetrospectiveInputQueries>();
        services.AddCommandHandler<RunRetrospective.Command, RunRetrospective.Response, RunRetrospective.Handler>();
        services.AddIntegrationEventHandler<RetrospectiveRunStarted, RetrospectiveRunStartedHandler>();
        services.AddIntegrationEventHandler<RetrospectiveRunCompleted, RetrospectiveRunCompletedHandler>();
        services.AddIntegrationEventHandler<RetrospectiveRunFailed, RetrospectiveRunFailedHandler>();
        services.AddSingleton<RetrospectiveScheduler>();
        services.AddHostedService(provider => provider.GetRequiredService<RetrospectiveScheduler>());

        return services;
    }

    public static IEndpointRouteBuilder MapImprovementEndpoints(this IEndpointRouteBuilder routes)
    {
        GetIssueDiagnosis.Map(routes);
        RunRetrospective.Endpoint.Map(routes);
        GetRetrospectiveSchedule.Map(routes);

        return routes;
    }
}
