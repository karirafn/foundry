using System.Net;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.DeadLetters.DeadLetterEndpointsTests;

public sealed class WhenNoSessionIsPresented(FoundryWebAppFactory factory) : IClassFixture<FoundryWebAppFactory>
{
    private readonly HttpClient _client = factory.CreateAnonymousClient();

    [Fact]
    public async Task Replay_Answers401()
    {
        // Act
        using HttpResponseMessage response = await _client.PostAsync(
            new Uri("/api/system/dead-letters/replay", UriKind.Relative),
            content: null,
            TestContext.Current.CancellationToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Discard_Answers401()
    {
        // Act
        using HttpResponseMessage response = await _client.DeleteAsync(
            new Uri("/api/system/dead-letters", UriKind.Relative),
            TestContext.Current.CancellationToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }
}
