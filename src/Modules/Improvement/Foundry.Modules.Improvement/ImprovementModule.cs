using Foundry.Modules.Improvement.Features.Intake;
<<<<<<< HEAD
using Foundry.Modules.Improvement.Features.Packet;
=======
using Foundry.Modules.Improvement.Features.Postmortems;
using Foundry.Modules.Issues.Contracts.Events;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared.Infrastructure;
>>>>>>> 66d4b760 (feat(workers): the postmortem role diagnoses a finished issue that had friction)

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
<<<<<<< HEAD
        services.AddScoped<MetricsPacketBuilder>();
        services.AddHostedService<PacketRetentionService>();
=======
        services.AddIntegrationEventHandler<IssueFinished, IssueFinishedHandler>();
        services.AddIntegrationEventHandler<PostmortemRunCompleted, PostmortemRunCompletedHandler>();
>>>>>>> 66d4b760 (feat(workers): the postmortem role diagnoses a finished issue that had friction)

        return services;
    }

    public static IEndpointRouteBuilder MapImprovementEndpoints(this IEndpointRouteBuilder routes)
    {
        GetIssueDiagnosis.Map(routes);

        return routes;
    }
}
