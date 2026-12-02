using System.Net;

using Foundry.Modules.Monitoring.Contracts.Commands;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Providers.IssueFiling;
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

public sealed class FindIssueByMarkerAsync
{
    private static readonly Uri ValidBaseUrl = new("https://api.github.com");
    private const string ValidToken = "test-token";

    private static RepositorySlug ValidSlug =>
        RepositorySlug.Create("owner/repo").ValueOrThrow();

    private static GitHubHttpClient BuildSut(DelegatingHandler handler) =>
        new(
            new HttpClient(handler),
            NullLogger<GitHubHttpClient>.Instance,
            new DefaultBranchCache(new MemoryCache(Options.Create(new MemoryCacheOptions()))),
            new InMemoryProviderRateBudget(),
            TimeProvider.System);

    private const string Marker = "<!-- foundry-suggestion:abc -->";

    private static Task<Result<MarkerSearch>> Find(GitHubHttpClient sut) =>
        sut.FindIssueByMarkerAsync(ValidBaseUrl, ValidSlug, Marker, ValidToken, CancellationToken.None);

    [Fact]
    public async Task WhenSearching_ReadsTheHundredMostRecentlyCreatedIssuesInAnyState()
    {
        // Arrange
        FakeHandler handler = new(HttpStatusCode.OK, "[]");
        GitHubHttpClient sut = BuildSut(handler);

        // Act
        await Find(sut);

        // Assert
        handler.LastRequest!.RequestUri!.PathAndQuery
            .ShouldBe("/repos/owner/repo/issues?state=all&sort=created&direction=desc&per_page=100");
    }

    [Fact]
    public async Task WhenAnIssueBodyHoldsTheMarker_ReturnsThatIssue()
    {
        // Arrange
        FakeHandler handler = new(HttpStatusCode.OK, """
            [
              { "number": 9, "html_url": "https://github.com/owner/repo/issues/9", "body": "other", "labels": [] },
              { "number": 8, "html_url": "https://github.com/owner/repo/issues/8", "body": "text\n\n<!-- foundry-suggestion:abc -->", "labels": [{ "name": "foundry" }] }
            ]
            """);
        GitHubHttpClient sut = BuildSut(handler);

        // Act
        Result<MarkerSearch> result = await Find(sut);

        // Assert
        MarkerSearch.Found found = result.ValueOrThrow().ShouldBeOfType<MarkerSearch.Found>();
        found.Issue.ShouldSatisfyAllConditions(
            issue => issue.Number.ShouldBe(8),
            issue => issue.Url.ShouldBe("https://github.com/owner/repo/issues/8"),
            issue => issue.Labels.ShouldBe(["foundry"]));
    }

    [Fact]
    public async Task WhenOnlyAPullRequestBodyHoldsTheMarker_ReturnsNotFound()
    {
        // Arrange
        FakeHandler handler = new(HttpStatusCode.OK, """
            [
              { "number": 7, "html_url": "https://github.com/owner/repo/pull/7", "body": "<!-- foundry-suggestion:abc -->", "pull_request": { "url": "https://api.github.com/repos/owner/repo/pulls/7" } }
            ]
            """);
        GitHubHttpClient sut = BuildSut(handler);

        // Act
        Result<MarkerSearch> result = await Find(sut);

        // Assert
        result.ValueOrThrow().ShouldBeOfType<MarkerSearch.NotFound>();
    }

    [Fact]
    public async Task WhenNoBodyHoldsTheMarker_ReturnsNotFound()
    {
        // Arrange
        FakeHandler handler = new(HttpStatusCode.OK, """
            [{ "number": 9, "html_url": "https://github.com/owner/repo/issues/9", "body": "<!-- foundry-suggestion:other -->" }]
            """);
        GitHubHttpClient sut = BuildSut(handler);

        // Act
        Result<MarkerSearch> result = await Find(sut);

        // Assert
        result.ValueOrThrow().ShouldBeOfType<MarkerSearch.NotFound>();
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task WhenTheTokenIsRefused_FailsRefused(HttpStatusCode statusCode)
    {
        // Arrange
        FakeHandler handler = new(statusCode, """{ "message": "Not Found" }""");
        GitHubHttpClient sut = BuildSut(handler);

        // Act
        Result<MarkerSearch> result = await Find(sut);

        // Assert
        result.ErrorOrThrow().Code.ShouldBe(RunPublishingErrors.RefusedCode);
    }

    [Fact]
    public async Task WhenTheProviderAnswersServerError_FailsTransient()
    {
        // Arrange
        FakeHandler handler = new(HttpStatusCode.ServiceUnavailable, "{}");
        GitHubHttpClient sut = BuildSut(handler);

        // Act
        Result<MarkerSearch> result = await Find(sut);

        // Assert
        RunPublishingErrors.IsTransient(result.ErrorOrThrow()).ShouldBeTrue();
    }
}
