using System.Net;

using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Infrastructure;
using Foundry.Modules.Monitoring.Infrastructure.GitHub;
using Foundry.Modules.Monitoring.Infrastructure.RateBudget;
using Foundry.Shared;
using Foundry.Testing;

using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Infrastructure.GitHubHttpClientTests;

public sealed class ReachesRepositoryAsync
{
    private static readonly Uri ValidBaseUrl = new("https://api.github.com");

    private static RepositorySlug ValidSlug =>
        RepositorySlug.Create("owner/repo").ValueOrThrow();

    private static GitHubHttpClient CreateSut(FakeHandler handler) =>
        new(
            new HttpClient(handler),
            NullLogger<GitHubHttpClient>.Instance,
            new DefaultBranchCache(new MemoryCache(Options.Create(new MemoryCacheOptions()))),
            new InMemoryProviderRateBudget(),
            TimeProvider.System);

    private static Task<Result<bool>> ReachesAsync(GitHubHttpClient sut, Uri? baseUrl = null) =>
        sut.ReachesRepositoryAsync(baseUrl ?? ValidBaseUrl, ValidSlug, "ghp_token", CancellationToken.None);

    [Fact]
    public async Task WhenChecking_RequestsOneCollaborator()
    {
        // Arrange
        FakeHandler handler = new(HttpStatusCode.OK, "[]");
        GitHubHttpClient sut = CreateSut(handler);

        // Act
        await ReachesAsync(sut);

        // Assert
        HttpRequestMessage request = handler.LastRequest.ShouldNotBeNull();
        request.Method.ShouldBe(HttpMethod.Get);
        request.RequestUri.ShouldNotBeNull().PathAndQuery.ShouldBe("/repos/owner/repo/collaborators?per_page=1");
        request.Headers.Authorization.ShouldNotBeNull().Parameter.ShouldBe("ghp_token");
    }

    [Fact]
    public async Task WhenGitHubReturns200_ReturnsReached()
    {
        // Arrange
        GitHubHttpClient sut = CreateSut(new FakeHandler(HttpStatusCode.OK, "[]"));

        // Act
        Result<bool> result = await ReachesAsync(sut);

        // Assert
        result.ShouldBeOfType<Result<bool>.Success>().Value.ShouldBeTrue();
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task WhenGitHubRefusesTheRepository_ReturnsNotReached(HttpStatusCode statusCode)
    {
        // Arrange
        GitHubHttpClient sut = CreateSut(new FakeHandler(statusCode, "{}"));

        // Act
        Result<bool> result = await ReachesAsync(sut);

        // Assert
        result.ShouldBeOfType<Result<bool>.Success>().Value.ShouldBeFalse();
    }

    [Fact]
    public async Task WhenGitHubReturns403RateLimited_ReturnsRateLimitExhaustedFailure()
    {
        // Arrange
        FakeHandler handler = new(HttpStatusCode.Forbidden, "{}");
        handler.ResponseHeaders["X-RateLimit-Remaining"] = "0";
        GitHubHttpClient sut = CreateSut(handler);

        // Act
        Result<bool> result = await ReachesAsync(sut);

        // Assert
        result.ShouldBeOfType<Result<bool>.Failure>().Error.Code.ShouldBe("GitHub.RateLimitExhausted");
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    public async Task WhenGitHubReturnsAnyOtherStatus_ReturnsFailure(HttpStatusCode statusCode)
    {
        // Arrange
        GitHubHttpClient sut = CreateSut(new FakeHandler(statusCode, "{}"));

        // Act
        Result<bool> result = await ReachesAsync(sut);

        // Assert
        result.ShouldBeOfType<Result<bool>.Failure>();
    }

    [Fact]
    public async Task WhenBaseUrlHasNonHttpsScheme_ReturnsInvalidBaseUrlFailureWithoutCalling()
    {
        // Arrange
        FakeHandler handler = new(HttpStatusCode.OK, "[]");
        GitHubHttpClient sut = CreateSut(handler);

        // Act
        Result<bool> result = await ReachesAsync(sut, new Uri("http://api.github.com"));

        // Assert
        result.ShouldBeOfType<Result<bool>.Failure>().Error.Code.ShouldBe("GitHub.InvalidBaseUrl");
        handler.AllRequests.ShouldBeEmpty();
    }
}
