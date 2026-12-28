using System.Net.WebSockets;

using Microsoft.AspNetCore.Http;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Access.DashboardAccessGuardTests;

public sealed class WhenOriginIsAllowed : IAsyncDisposable
{
    private readonly FoundryWebAppFactory _factory = new();

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _factory.DisposeAsync();
    }

    [Theory]
    [InlineData("localhost", "http://localhost:4200")]
    [InlineData("127.0.0.1:5000", "http://127.0.0.1:4200")]
    [InlineData("LOCALHOST", "HTTP://LOCALHOST:4200")]
    [InlineData("localhost:7123", "https://localhost:7123")]
    [InlineData("[::1]:7123", "https://[::1]:7123")]
    public async Task OnAGet_IsServed(string host, string origin)
    {
        // Act
        HttpContext response = await DashboardAccessRequests.GetAsync(_factory, host, origin);

        // Assert
        response.Response.StatusCode.ShouldBe(StatusCodes.Status200OK);
    }

    [Fact]
    public async Task OnAPost_IsServed()
    {
        // Act
        HttpContext response = await DashboardAccessRequests.PostNegotiateAsync(_factory, "localhost", "http://localhost:4200");

        // Assert
        response.Response.StatusCode.ShouldBe(StatusCodes.Status200OK);
    }

    [Fact]
    public async Task OnAHubUpgrade_Connects()
    {
        // Act
        using WebSocket socket = await DashboardAccessRequests.ConnectHubAsync(_factory, "localhost", "http://localhost:4200");

        // Assert
        socket.State.ShouldBe(WebSocketState.Open);
    }

    [Fact]
    public async Task WithoutAnOrigin_IsServed()
    {
        // Act
        HttpContext response = await DashboardAccessRequests.GetAsync(_factory, "localhost");

        // Assert
        response.Response.StatusCode.ShouldBe(StatusCodes.Status200OK);
    }

    [Fact]
    public async Task WithoutAnOrigin_AHubUpgradeConnects()
    {
        // Act
        using WebSocket socket = await DashboardAccessRequests.ConnectHubAsync(_factory, "localhost", origin: null);

        // Assert
        socket.State.ShouldBe(WebSocketState.Open);
    }
}
