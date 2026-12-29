using System.Net.WebSockets;

using Microsoft.AspNetCore.Cors.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Access.DashboardAccessGuardTests;

public sealed class WhenAnExtraOriginIsConfigured : IAsyncDisposable
{
    private const string ExtraOrigin = "https://foundry.lan:8443";

    private readonly FoundryWebAppFactory _baseFactory = new();
    private readonly WebApplicationFactory<Program> _factory;

    public WhenAnExtraOriginIsConfigured()
    {
        _factory = _baseFactory.WithWebHostBuilder(builder =>
            builder.UseSetting(DashboardAccessRequests.ConfigurationKey + ":0", "HTTPS://Foundry.LAN:8443/"));
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _factory.DisposeAsync();
        await _baseFactory.DisposeAsync();
    }

    [Fact]
    public async Task ItsHostAndOrigin_AreServed()
    {
        // Act
        HttpContext response = await DashboardAccessRequests.GetAsync(_factory, "foundry.lan:5000", ExtraOrigin);

        // Assert
        response.Response.StatusCode.ShouldBe(StatusCodes.Status200OK);
    }

    [Fact]
    public async Task ItsOrigin_OpensAHub()
    {
        // Act
        using WebSocket socket = await DashboardAccessRequests.ConnectHubAsync(_factory, "localhost", ExtraOrigin);

        // Assert
        socket.State.ShouldBe(WebSocketState.Open);
    }

    [Fact]
    public async Task TheBuiltInOrigins_AreStillServed()
    {
        // Act
        HttpContext response = await DashboardAccessRequests.GetAsync(_factory, "localhost", "http://localhost:4200");

        // Assert
        response.Response.StatusCode.ShouldBe(StatusCodes.Status200OK);
    }

    [Fact]
    public void TheDevServerCorsPolicy_AllowsTheSameOrigins()
    {
        // Act
        CorsPolicy? policy = _factory.Services.GetRequiredService<IOptions<CorsOptions>>().Value.GetPolicy("AngularDevServer");

        // Assert
        policy.ShouldNotBeNull().Origins.ShouldBe(
            ["http://localhost:4200", "http://127.0.0.1:4200", ExtraOrigin],
            ignoreOrder: true);
    }
}
