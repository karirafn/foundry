using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Access.DashboardAccessGuardTests;

public sealed class WhenAnAllowedOriginIsInvalid : IAsyncDisposable
{
    private readonly FoundryWebAppFactory _baseFactory = new();

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _baseFactory.DisposeAsync();
    }

    [Fact]
    public async Task StartupFails_NamingTheKeyAndTheEntry()
    {
        // Arrange
        await using WebApplicationFactory<Program> factory = _baseFactory.WithWebHostBuilder(builder =>
            builder.UseSetting(DashboardAccessRequests.ConfigurationKey + ":0", "foundry.lan"));

        // Act
        Exception failure = Should.Throw<Exception>(() => factory.Server);

        // Assert
        failure.ToString().ShouldContain(DashboardAccessRequests.ConfigurationKey);
        failure.ToString().ShouldContain("foundry.lan");
    }
}
