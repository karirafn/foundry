using System.Net;

using Foundry.Modules.Monitoring.Contracts.Commands;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Providers.IssueFiling;
using Foundry.Modules.Monitoring.Infrastructure;
using Foundry.Modules.Monitoring.Infrastructure.GitLab;
using Foundry.Modules.Monitoring.Infrastructure.RateBudget;
using Foundry.Shared;
using Foundry.Testing;

using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Infrastructure.GitLabHttpClientTests;

public sealed class FindIssueByMarkerAsync
{
    private static readonly Uri ValidBaseUrl = new("https://gitlab.com/api/v4");
    private const string ValidToken = "test-token";
    private const string ProjectUrl = "https://gitlab.com/api/v4/projects/group%2Fproject";

    private static RepositorySlug ValidSlug =>
        RepositorySlug.Create("group/project").ValueOrThrow();

    private static GitLabHttpClient BuildSut(DelegatingHandler handler) =>
        new(
            new HttpClient(handler),
            NullLogger<GitLabHttpClient>.Instance,
            new DefaultBranchCache(new MemoryCache(Options.Create(new MemoryCacheOptions()))),
            new InMemoryProviderRateBudget(),
            TimeProvider.System);

    private const string Marker = "<!-- foundry-suggestion:abc -->";

    private static Task<Result<MarkerSearch>> Find(GitLabHttpClient sut) =>
        sut.FindIssueByMarkerAsync(ValidBaseUrl, ValidSlug, Marker, ValidToken, CancellationToken.None);

    [Fact]
    public async Task WhenSearching_ReadsTheHundredMostRecentlyCreatedOpenIssues()
    {
        // Arrange
        FakeHandler handler = new(HttpStatusCode.OK, "[]");
        GitLabHttpClient sut = BuildSut(handler);

        // Act
        await Find(sut);

        // Assert
        handler.LastRequest!.RequestUri!.AbsoluteUri
            .ShouldBe($"{ProjectUrl}/issues?state=opened&order_by=created_at&sort=desc&per_page=100");
    }

    [Fact]
    public async Task WhenAnIssueDescriptionHoldsTheMarker_ReturnsThatIssue()
    {
        // Arrange
        FakeHandler handler = new(HttpStatusCode.OK, """
            [
              { "iid": 9, "web_url": "https://gitlab.com/group/project/-/issues/9", "description": "other", "labels": [] },
              { "iid": 8, "web_url": "https://gitlab.com/group/project/-/issues/8", "description": "text\n\n<!-- foundry-suggestion:abc -->", "labels": ["foundry"] }
            ]
            """);
        GitLabHttpClient sut = BuildSut(handler);

        // Act
        Result<MarkerSearch> result = await Find(sut);

        // Assert
        MarkerSearch.Found found = result.ValueOrThrow().ShouldBeOfType<MarkerSearch.Found>();
        found.Issue.ShouldSatisfyAllConditions(
            issue => issue.Number.ShouldBe(8),
            issue => issue.Url.ShouldBe("https://gitlab.com/group/project/-/issues/8"),
            issue => issue.Labels.ShouldBe(["foundry"]));
    }

    [Fact]
    public async Task WhenNoDescriptionHoldsTheMarker_ReturnsNotFound()
    {
        // Arrange
        FakeHandler handler = new(HttpStatusCode.OK, """
            [{ "iid": 9, "web_url": "https://gitlab.com/group/project/-/issues/9", "description": "<!-- foundry-suggestion:other -->" }]
            """);
        GitLabHttpClient sut = BuildSut(handler);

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
        FakeHandler handler = new(statusCode, """{ "message": "404 Project Not Found" }""");
        GitLabHttpClient sut = BuildSut(handler);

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
        GitLabHttpClient sut = BuildSut(handler);

        // Act
        Result<MarkerSearch> result = await Find(sut);

        // Assert
        RunPublishingErrors.IsTransient(result.ErrorOrThrow()).ShouldBeTrue();
    }
}
