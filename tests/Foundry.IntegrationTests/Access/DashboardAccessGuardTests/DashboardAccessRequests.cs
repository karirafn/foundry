using System.Net.WebSockets;
using System.Text;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Primitives;

using Xunit;

namespace Foundry.IntegrationTests.Access.DashboardAccessGuardTests;

/// <summary>
/// Sends requests through <see cref="TestServer.SendAsync(Action{HttpContext}, CancellationToken)"/> so each test
/// controls the <c>Host</c> and <c>Origin</c> headers and the connection's local port. Each main-port request carries an
/// Operator Session, so a request the guard lets through reaches the endpoint; ingress-port requests carry none.
/// </summary>
internal static class DashboardAccessRequests
{
    internal const string ApiPath = "/api/accounts";
    internal const string NegotiatePath = "/hubs/issues/negotiate";
    internal const string HubPath = "/hubs/issues";
    internal const string ConfigurationKey = "Access:AllowedOrigins";

    internal static Task<HttpContext> GetAsync(
        WebApplicationFactory<Program> factory,
        string host,
        StringValues origin = default,
        int localPort = 0,
        string path = ApiPath) =>
        SendAsync(factory, HttpMethods.Get, path, host, origin, localPort);

    internal static Task<HttpContext> PostNegotiateAsync(
        WebApplicationFactory<Program> factory,
        string host,
        StringValues origin = default) =>
        SendAsync(factory, HttpMethods.Post, NegotiatePath, host, origin, localPort: 0, query: "?negotiateVersion=1");

    /// <summary>Opens a WebSocket to the issue hub, or throws when the upgrade is refused.</summary>
    internal static async Task<WebSocket> ConnectHubAsync(
        WebApplicationFactory<Program> factory,
        string host,
        string? origin)
    {
        string sessionCookie = await OperatorSessionCookie.SignInAsync(factory);
        WebSocketClient client = factory.Server.CreateWebSocketClient();
        client.ConfigureRequest = request =>
        {
            request.Headers.Cookie = sessionCookie;
            if (origin is not null)
            {
                request.Headers.Origin = origin;
            }
        };

        return await client.ConnectAsync(new Uri($"wss://{host}{HubPath}"), TestContext.Current.CancellationToken);
    }

    internal static async Task<string> ReadBodyAsync(HttpContext context)
    {
        using StreamReader reader = new(context.Response.Body, Encoding.UTF8);
        return await reader.ReadToEndAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<HttpContext> SendAsync(
        WebApplicationFactory<Program> factory,
        string method,
        string path,
        string host,
        StringValues origin,
        int localPort,
        string query = "")
    {
        string? sessionCookie = localPort == 0 ? await OperatorSessionCookie.SignInAsync(factory) : null;
        return await factory.Server.SendAsync(context =>
        {
            if (sessionCookie is not null)
            {
                context.Request.Headers.Cookie = sessionCookie;
            }

            context.Request.Method = method;
            context.Request.Path = path;
            context.Request.QueryString = new QueryString(query.Length == 0 ? null : query);
            context.Request.Scheme = localPort == 0 ? "https" : "http";
            context.Request.Host = new HostString(host);
            context.Connection.LocalPort = localPort;

            if (origin.Count > 0)
            {
                context.Request.Headers.Origin = origin;
            }
        });
    }
}
