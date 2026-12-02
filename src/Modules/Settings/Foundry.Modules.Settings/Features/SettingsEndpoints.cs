using Foundry.Modules.Settings.Features.AwaitingInput;
using Foundry.Modules.Settings.Features.Dispatch;
using Foundry.Modules.Settings.Features.FoundryRepository;
using Foundry.Modules.Settings.Features.ProviderHosts;
using Foundry.Modules.Settings.Features.SelfImprovement;
using Foundry.Modules.Settings.Features.Webhooks;
using Foundry.Modules.Settings.Features.WorkerConfig;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Foundry.Modules.Settings.Features;

internal static class SettingsEndpoints
{
    internal static IEndpointRouteBuilder MapSettingEndpoints(
        this IEndpointRouteBuilder routes,
        Action<RouteGroupBuilder> mapDispatchPauseEndpoints)
    {
        RouteGroupBuilder group = routes.MapGroup("/api/settings")
            .WithTags("Settings");

        GetSettings.Endpoint.Map(group);
        UpdateWorkerLimits.Endpoint.Map(group);
        UpdateDispatchSettings.Endpoint.Map(group);
        mapDispatchPauseEndpoints(group);
        UpdateWorkerImageConfiguration.Endpoint.Map(group);
        UpdateNestedDocker.Endpoint.Map(group);
        UpdateSelfImprovement.Endpoint.Map(group);
        UpdateFoundryRepository.Endpoint.Map(group);
        UpdateWorkerEnvironment.Endpoint.Map(group);
        UpdateClaudeCodeSettings.Endpoint.Map(group);
        RetryImageBuild.Endpoint.Map(group);
        UpdateAllowedProviderHosts.Endpoint.Map(group);
        UpdateWebhookSettings.Endpoint.Map(group);
        UpdateAwaitingInputSettings.Endpoint.Map(group);

        return routes;
    }
}
