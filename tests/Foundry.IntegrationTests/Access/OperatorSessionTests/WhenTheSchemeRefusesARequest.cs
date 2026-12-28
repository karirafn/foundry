using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Access.OperatorSessionTests;

/// <summary>Cookie authentication redirects to a login path by default; the API answers with a status code instead.</summary>
public sealed class WhenTheSchemeRefusesARequest : IAsyncDisposable
{
    private readonly FoundryWebAppFactory _factory = new();

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _factory.DisposeAsync();
    }

    [Theory]
    [InlineData("/api/accounts")]
    [InlineData("/hubs/issues")]
    [InlineData("/board")]
    public async Task AChallenge_Answers401WithoutARedirect(string path)
    {
        // Arrange
        await using AsyncServiceScope scope = _factory.Services.CreateAsyncScope();
        DefaultHttpContext context = Request(scope, path);

        // Act
        await context.ChallengeAsync();

        // Assert
        context.Response.StatusCode.ShouldBe(StatusCodes.Status401Unauthorized);
        context.Response.Headers.Location.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("/api/accounts")]
    [InlineData("/hubs/issues")]
    [InlineData("/board")]
    public async Task AForbiddenRequest_Answers403WithoutARedirect(string path)
    {
        // Arrange
        await using AsyncServiceScope scope = _factory.Services.CreateAsyncScope();
        DefaultHttpContext context = Request(scope, path);

        // Act
        await context.ForbidAsync();

        // Assert
        context.Response.StatusCode.ShouldBe(StatusCodes.Status403Forbidden);
        context.Response.Headers.Location.ShouldBeEmpty();
    }

    private static DefaultHttpContext Request(AsyncServiceScope scope, string path)
    {
        DefaultHttpContext context = new() { RequestServices = scope.ServiceProvider };
        context.Request.Scheme = "https";
        context.Request.Host = new HostString("localhost");
        context.Request.Path = path;
        return context;
    }
}
