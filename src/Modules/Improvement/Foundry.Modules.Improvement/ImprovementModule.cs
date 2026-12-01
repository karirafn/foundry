using Foundry.Modules.Improvement.Features.Intake;
using Foundry.Modules.Improvement.Features.Packet;
using Foundry.Modules.Improvement.Features.Postmortems;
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

        return services;
    }

    public static IEndpointRouteBuilder MapImprovementEndpoints(this IEndpointRouteBuilder routes)
    {
        GetIssueDiagnosis.Map(routes);

        return routes;
    }
}
