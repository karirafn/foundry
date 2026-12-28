using Microsoft.AspNetCore.Http;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Access.DashboardAccessGuardTests;

public sealed class WhenHostIsForeign : IAsyncDisposable
{
    private readonly FoundryWebAppFactory _factory = new();

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _factory.DisposeAsync();
    }

    [Theory]
    [InlineData("attacker.example")]
    [InlineData("attacker.example:5000")]
    [InlineData("localhost.attacker.example")]
    [InlineData("10.0.0.5")]
    public async Task OnTheMainPort_Returns400NamingTheKey(string host)
    {
        // Act
        HttpContext response = await DashboardAccessRequests.GetAsync(_factory, host);

        // Assert
        response.Response.StatusCode.ShouldBe(StatusCodes.Status400BadRequest);
        response.Response.ContentType.ShouldBe("application/problem+json");
        (await DashboardAccessRequests.ReadBodyAsync(response)).ShouldContain(DashboardAccessRequests.ConfigurationKey);
    }

    [Fact]
    public async Task ForAHubUpgrade_IsRefused()
    {
        // Act
        InvalidOperationException refusal = await Should.ThrowAsync<InvalidOperationException>(
            DashboardAccessRequests.ConnectHubAsync(_factory, "attacker.example", origin: null));

        // Assert
        refusal.Message.ShouldContain("400");
    }

    [Fact]
    public async Task OnTheWebhookPort_IsServedAsToday()
    {
        // Act
        HttpContext response = await DashboardAccessRequests.GetAsync(
            _factory,
            "hooks.example.com",
            origin: "https://attacker.example",
            localPort: Foundry.Modules.Monitoring.Features.Webhooks.Ingress.WebhookIngressOptions.DefaultPort,
            path: "/webhooks/probe/" + new string('a', 64));

        // Assert
        response.Response.StatusCode.ShouldBe(StatusCodes.Status404NotFound);
        response.Response.ContentLength.GetValueOrDefault().ShouldBe(0);
    }

    [Fact]
    public async Task OnThePackageSourceProxyPort_IsServedAsToday()
    {
        // Act
        HttpContext response = await DashboardAccessRequests.GetAsync(
            _factory,
            "host.docker.internal:" + Foundry.Modules.Monitoring.Features.PackageSourceProxy.PackageSourceProxyOptions.DefaultProxyPort,
            origin: "null",
            localPort: Foundry.Modules.Monitoring.Features.PackageSourceProxy.PackageSourceProxyOptions.DefaultProxyPort,
            path: $"/package-sources/{Guid.NewGuid()}/index.json");

        // Assert
        response.Response.StatusCode.ShouldBe(StatusCodes.Status401Unauthorized);
    }
}
