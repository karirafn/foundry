using Foundry.Shared.Infrastructure.Http.Ingress;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Primitives;

namespace Foundry.WebApi.Access;

/// <summary>
/// Refuses a main-port request whose <c>Host</c> or <c>Origin</c> is not the dashboard's own, so a web page open in
/// the operator's browser cannot call the API or open a hub. CORS alone does not cover this: it lets a cross-origin
/// POST run and only hides its response, and it does not apply to WebSockets at all.
/// </summary>
internal static class DashboardAccessGuard
{
    private const string HostNotAllowedDetail =
        $"The Host header names an address the dashboard is not served from. Add the dashboard's origin to {DashboardOrigins.ConfigurationKey}.";

    private const string OriginNotAllowedDetail =
        $"The request comes from a page outside the dashboard. Add the dashboard's origin to {DashboardOrigins.ConfigurationKey}.";

    public static IServiceCollection AddDashboardOrigins(this IServiceCollection services) =>
        services.AddSingleton(sp => DashboardOrigins.FromConfiguration(sp.GetRequiredService<IConfiguration>()));

    /// <summary>
    /// Register right after the ingress port guard. Ingress ports are skipped: webhook deliveries carry the public
    /// tunnel's host name and workers reach the Package Source Proxy as <c>host.docker.internal</c>. The origins are
    /// read here, so an invalid entry fails startup rather than the first request.
    /// </summary>
    public static IApplicationBuilder UseDashboardAccessGuard(this IApplicationBuilder app)
    {
        DashboardOrigins origins = app.ApplicationServices.GetRequiredService<DashboardOrigins>();

        return app.Use(async (context, next) =>
        {
            if (IngressPortGuard.IsIngressPortRequest(context))
            {
                await next(context);
                return;
            }

            if (!origins.AllowsHost(context.Request.Host.Host))
            {
                await RefuseAsync(context, StatusCodes.Status400BadRequest, "Host not allowed", HostNotAllowedDetail);
                return;
            }

            if (!AllowsOrigin(context.Request, origins))
            {
                await RefuseAsync(context, StatusCodes.Status403Forbidden, "Origin not allowed", OriginNotAllowedDetail);
                return;
            }

            await next(context);
        });
    }

    private static bool AllowsOrigin(HttpRequest request, DashboardOrigins origins)
    {
        StringValues values = request.Headers.Origin;
        if (values.Count == 0)
        {
            return true;
        }

        if (values.Count > 1 || values[0] is not { } origin)
        {
            return false;
        }

        string ownOrigin = $"{request.Scheme}://{request.Host.Value}";
        return string.Equals(origin, ownOrigin, StringComparison.OrdinalIgnoreCase) || origins.AllowsOrigin(origin);
    }

    private static Task RefuseAsync(HttpContext context, int status, string title, string detail) =>
        Results.Problem(detail: detail, statusCode: status, title: title).ExecuteAsync(context);
}
