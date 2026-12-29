using System.Net;
using System.Net.Http.Json;

using Foundry.IntegrationTests.DeadLetters.DeadLetterEndpointsTests;
using Foundry.Modules.Workers.Features.DockerAvailability;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Modules.Workers.Health.GetSystemStatusTests;

/// <summary>
/// <c>GET /api/system/status</c> seeds the undelivered-events banner and the count the discard dialog names, read
/// from the outbox at the time of the request.
/// </summary>
public sealed class WhenEventsAreUndelivered : IAsyncDisposable
{
    private readonly FoundryWebAppFactory _factory = FoundryWebAppFactory.WithOverrides(_ => { });

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task WhenNoDeadLetterExists_ReturnsZeroAndNoMessage()
    {
        // Act
        SystemStatus status = await GetStatusAsync();

        // Assert
        status.DeadLetterCount.ShouldBe(0);
        status.DeadLetterMessage.ShouldBeNull();
    }

    [Fact]
    public async Task WhenDeadLettersExist_ReturnsTheirCountAndTheServerBuiltMessage()
    {
        // Arrange
        await DeadLetterSeeder.SeedDeadLetterAsync(_factory, "first", TestContext.Current.CancellationToken);
        await DeadLetterSeeder.SeedDeadLetterAsync(_factory, "second", TestContext.Current.CancellationToken);

        // Act
        SystemStatus status = await GetStatusAsync();

        // Assert
        status.DeadLetterCount.ShouldBe(2);
        status.DeadLetterMessage.ShouldBe("2 internal events could not be delivered: DeadLetterEndpointProbeEvent (2).");
    }

    private async Task<SystemStatus> GetStatusAsync()
    {
        using HttpClient client = _factory.CreateClient();
        HttpResponseMessage response = await client.GetAsync(
            new Uri("/api/system/status", UriKind.Relative),
            TestContext.Current.CancellationToken);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        SystemStatus? status = await response.Content.ReadFromJsonAsync<SystemStatus>(
            TestContext.Current.CancellationToken);
        status.ShouldNotBeNull();
        return status;
    }
}
