using Foundry.Modules.Improvement.Contracts;
using Foundry.WebApi.Hubs;

using Microsoft.Extensions.DependencyInjection;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Hubs.SignalRRegistrationTests;

public sealed class SuggestionBroadcasterResolution : IAsyncDisposable
{
    private readonly FoundryWebAppFactory _factory;

    public SuggestionBroadcasterResolution()
    {
        _factory = new FoundryWebAppFactory();
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _factory.DisposeAsync();
    }

    [Fact]
    public void ResolvesToSignalRSuggestionBroadcaster()
    {
        // Arrange
        using IServiceScope scope = _factory.Services.CreateScope();

        // Act
        ISuggestionBroadcaster broadcaster = scope.ServiceProvider.GetRequiredService<ISuggestionBroadcaster>();

        // Assert
        broadcaster.ShouldBeOfType<SignalRSuggestionBroadcaster>();
    }
}
