using System.Net;

using Microsoft.AspNetCore.Authentication;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Access.OperatorSessionTests;

public sealed class WhenTheAccessKeyIsCorrect : IAsyncDisposable
{
    private readonly FoundryWebAppFactory _factory = new();

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task Returns204AndSetsAnHttpOnlyStrictSecureSessionCookie()
    {
        // Arrange
        using HttpClient client = _factory.CreateClient();

        // Act
        using HttpResponseMessage response = await OperatorSessionRequests.SignInAsync(
            client,
            OperatorSessionRequests.ReadAccessKey(_factory));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        string[] attributes = Attributes(response);
        attributes.ShouldContain("httponly");
        attributes.ShouldContain("samesite=strict");
        attributes.ShouldContain("secure");
    }

    [Fact]
    public async Task TheCookieIsPersistentForThirtyDays()
    {
        // Arrange
        using HttpClient client = _factory.CreateClient();
        DateTimeOffset before = DateTimeOffset.UtcNow;

        // Act
        using HttpResponseMessage response = await OperatorSessionRequests.SignInAsync(
            client,
            OperatorSessionRequests.ReadAccessKey(_factory));

        // Assert
        string expires = Attributes(response).Single(attribute => attribute.StartsWith("expires=", StringComparison.Ordinal));
        DateTimeOffset expiry = DateTimeOffset.Parse(expires["expires=".Length..], System.Globalization.CultureInfo.InvariantCulture);
        expiry.ShouldBeInRange(before.AddDays(30).AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(30).AddMinutes(1));
    }

    [Fact]
    public async Task OverHttp_TheCookieIsNotSecure()
    {
        // Arrange
        using HttpClient client = _factory.CreateClient(new() { BaseAddress = new Uri("http://localhost") });

        // Act
        using HttpResponseMessage response = await OperatorSessionRequests.SignInAsync(
            client,
            OperatorSessionRequests.ReadAccessKey(_factory));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        Attributes(response).ShouldNotContain("secure");
    }

    [Fact]
    public async Task TheCookieAuthenticatesTheOperator()
    {
        // Arrange
        string cookie = await OperatorSessionRequests.SignInForCookieAsync(_factory);

        // Act
        AuthenticateResult result = await OperatorSessionRequests.AuthenticateAsync(_factory, cookie);

        // Assert
        result.Succeeded.ShouldBeTrue();
    }

    [Fact]
    public async Task TheCookieDoesNotContainTheKey()
    {
        // Act
        string cookie = await OperatorSessionRequests.SignInForCookieAsync(_factory);

        // Assert
        cookie.ShouldNotContain(OperatorSessionRequests.ReadAccessKey(_factory));
    }

    private static string[] Attributes(HttpResponseMessage response)
    {
        string? setCookie = OperatorSessionRequests.SessionSetCookie(response);
        setCookie.ShouldNotBeNull();
        return [.. setCookie.Split(';').Skip(1).Select(attribute => attribute.Trim().ToLowerInvariant())];
    }
}
