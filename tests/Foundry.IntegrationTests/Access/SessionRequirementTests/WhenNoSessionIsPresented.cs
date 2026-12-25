using System.Net;

using Microsoft.AspNetCore.TestHost;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Access.SessionRequirementTests;

public sealed class WhenNoSessionIsPresented : IAsyncDisposable
{
    private readonly FoundryWebAppFactory _factory = new();
    private readonly HttpClient _client;

    public WhenNoSessionIsPresented()
    {
        _client = _factory.CreateAnonymousClient();
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task AnApiRequest_Answers401()
    {
        // Act
        using HttpResponseMessage response = await _client.GetAsync(
            new Uri("/api/accounts", UriKind.Relative),
            TestContext.Current.CancellationToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData("/hubs/issues")]
    [InlineData("/hubs/system")]
    [InlineData("/hubs/workers")]
    [InlineData("/hubs/suggestions")]
    public async Task AHubNegotiation_Answers401(string hub)
    {
        // Act
        using HttpResponseMessage response = await _client.PostAsync(
            new Uri(hub + "/negotiate?negotiateVersion=1", UriKind.Relative),
            content: null,
            TestContext.Current.CancellationToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData("/hubs/issues")]
    [InlineData("/hubs/system")]
    [InlineData("/hubs/workers")]
    [InlineData("/hubs/suggestions")]
    public async Task AHubWebSocket_IsRefusedWith401(string hub)
    {
        // Arrange
        WebSocketClient client = _factory.Server.CreateWebSocketClient();

        // Act
        InvalidOperationException refusal = await Should.ThrowAsync<InvalidOperationException>(() =>
            client.ConnectAsync(new Uri("wss://localhost" + hub), TestContext.Current.CancellationToken));

        // Assert
        refusal.Message.ShouldContain("401");
    }
}
