using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Access.DashboardAccessGuardTests;

public sealed class WhenOriginIsForeign : IAsyncDisposable
{
    private readonly FoundryWebAppFactory _factory = new();

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _factory.DisposeAsync();
    }

    [Theory]
    [InlineData("https://attacker.example")]
    [InlineData("null")]
    [InlineData("http://localhost:4201")]
    [InlineData("https://localhost:4200")]
    [InlineData("http://localhost")]
    [InlineData("not an origin")]
    public async Task OnAGet_Returns403NamingTheKey(string origin)
    {
        // Act
        HttpContext response = await DashboardAccessRequests.GetAsync(_factory, "localhost", origin);

        // Assert
        response.Response.StatusCode.ShouldBe(StatusCodes.Status403Forbidden);
        response.Response.ContentType.ShouldBe("application/problem+json");
        (await DashboardAccessRequests.ReadBodyAsync(response)).ShouldContain(DashboardAccessRequests.ConfigurationKey);
    }

    [Theory]
    [InlineData("https://attacker.example")]
    [InlineData("null")]
    public async Task OnAPost_Returns403(string origin)
    {
        // Act
        HttpContext response = await DashboardAccessRequests.PostNegotiateAsync(_factory, "localhost", origin);

        // Assert
        response.Response.StatusCode.ShouldBe(StatusCodes.Status403Forbidden);
    }

    [Theory]
    [InlineData("https://attacker.example")]
    [InlineData("null")]
    public async Task OnAHubUpgrade_IsRefusedWith403(string origin)
    {
        // Act
        InvalidOperationException refusal = await Should.ThrowAsync<InvalidOperationException>(
            DashboardAccessRequests.ConnectHubAsync(_factory, "localhost", origin));

        // Assert
        refusal.Message.ShouldContain("403");
    }

    [Fact]
    public async Task WhenAnAllowedOriginIsSentTwice_Returns403()
    {
        // Act
        HttpContext response = await DashboardAccessRequests.GetAsync(
            _factory,
            "localhost",
            new StringValues(["http://localhost:4200", "http://localhost:4200"]));

        // Assert
        response.Response.StatusCode.ShouldBe(StatusCodes.Status403Forbidden);
    }
}
