using System.Net;
using System.Text;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Access.OperatorSessionTests;

public sealed class WhenTheAccessKeyIsNotCorrect : IAsyncDisposable
{
    private readonly FoundryWebAppFactory _factory = new();

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _factory.DisposeAsync();
    }

    [Theory]
    [InlineData("{\"accessKey\":\"not-the-key-but-long-enough-to-look-like-one\"}")]
    [InlineData("{\"accessKey\":\"\"}")]
    [InlineData("{\"accessKey\":null}")]
    [InlineData("{}")]
    public async Task Returns401ProblemAndSetsNoCookie(string body)
    {
        // Arrange
        using HttpClient client = _factory.CreateClient();
        using StringContent content = new(body, Encoding.UTF8, "application/json");

        // Act
        using HttpResponseMessage response = await OperatorSessionRequests.PostAsync(client, content);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        response.Content.Headers.ContentType?.MediaType.ShouldBe("application/problem+json");
        response.Headers.Contains("Set-Cookie").ShouldBeFalse();
    }

    [Fact]
    public async Task WithTheKeyAndTrailingCharacters_Returns401()
    {
        // Arrange
        using HttpClient client = _factory.CreateClient();

        // Act
        using HttpResponseMessage response = await OperatorSessionRequests.SignInAsync(
            client,
            OperatorSessionRequests.ReadAccessKey(_factory) + "x");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }
}
