using Foundry.Modules.Improvement.Features.Intake;
using Foundry.Modules.Improvement.Features.Packet;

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

        return services;
    }
}
