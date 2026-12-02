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

public sealed class CreateIssueAsync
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

    private const string CreatedJson = """
        { "number": 51, "html_url": "https://github.com/owner/repo/issues/51", "body": "b", "labels": [{ "name": "feature" }] }
        """;

    private static Task<Result<FiledIssue>> Create(GitHubHttpClient sut) =>
        sut.CreateIssueAsync(ValidBaseUrl, ValidSlug, "Title", "Body", ["foundry", "feature"], ValidToken, CancellationToken.None);

    [Fact]
    public async Task WhenCreated_PostsTitleBodyAndLabelsToTheIssuesEndpoint()
    {
        // Arrange
        FakeHandler handler = new(HttpStatusCode.Created, CreatedJson);
        GitHubHttpClient sut = BuildSut(handler);

        // Act
        await Create(sut);

        // Assert
        handler.ShouldSatisfyAllConditions(
            () => handler.LastRequest!.Method.ShouldBe(HttpMethod.Post),
            () => handler.LastRequest!.RequestUri!.AbsolutePath.ShouldBe("/repos/owner/repo/issues"),
            () => handler.LastRequestBody.ShouldBe("""{"title":"Title","body":"Body","labels":["foundry","feature"]}"""));
    }

    [Fact]
    public async Task WhenCreated_ReturnsTheNumberUrlAndTheLabelsTheResponseCarries()
    {
        // Arrange
        FakeHandler handler = new(HttpStatusCode.Created, CreatedJson);
        GitHubHttpClient sut = BuildSut(handler);

        // Act
        Result<FiledIssue> result = await Create(sut);

        // Assert
        result.ValueOrThrow().ShouldSatisfyAllConditions(
            issue => issue.Number.ShouldBe(51),
            issue => issue.Url.ShouldBe("https://github.com/owner/repo/issues/51"),
            issue => issue.Labels.ShouldBe(["feature"]));
    }

    [Fact]
    public async Task WhenTheResponseCarriesNoNumber_FailsTransient()
    {
        // Arrange
        FakeHandler handler = new(HttpStatusCode.Created, """{ "html_url": "https://github.com/owner/repo/issues/51" }""");
        GitHubHttpClient sut = BuildSut(handler);

        // Act
        Result<FiledIssue> result = await Create(sut);

        // Assert
        RunPublishingErrors.IsTransient(result.ErrorOrThrow()).ShouldBeTrue();
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task WhenTheTokenIsRefused_FailsRefused(HttpStatusCode statusCode)
    {
        // Arrange
        FakeHandler handler = new(statusCode, """{ "message": "Resource not accessible by personal access token" }""");
        GitHubHttpClient sut = BuildSut(handler);

        // Act
        Result<FiledIssue> result = await Create(sut);

        // Assert
        result.ErrorOrThrow().Code.ShouldBe(RunPublishingErrors.RefusedCode);
    }

    [Fact]
    public async Task WhenForbiddenByRateLimit_FailsTransient()
    {
        // Arrange
        FakeHandler handler = new(HttpStatusCode.Forbidden, """{ "message": "API rate limit exceeded" }""");
        handler.ResponseHeaders["X-RateLimit-Remaining"] = "0";
        GitHubHttpClient sut = BuildSut(handler);

        // Act
        Result<FiledIssue> result = await Create(sut);

        // Assert
        RunPublishingErrors.IsTransient(result.ErrorOrThrow()).ShouldBeTrue();
    }

    [Fact]
    public async Task WhenUnauthorized_FailsRejected()
    {
        // Arrange
        FakeHandler handler = new(HttpStatusCode.Unauthorized, """{ "message": "Bad credentials" }""");
        GitHubHttpClient sut = BuildSut(handler);

        // Act
        Result<FiledIssue> result = await Create(sut);

        // Assert
        result.ErrorOrThrow().Code.ShouldBe(RunPublishingErrors.RejectedCode);
    }

    [Fact]
    public async Task WhenUnprocessable_FailsPermanent()
    {
        // Arrange
        FakeHandler handler = new(HttpStatusCode.UnprocessableEntity, """{ "message": "Validation Failed" }""");
        GitHubHttpClient sut = BuildSut(handler);

        // Act
        Result<FiledIssue> result = await Create(sut);

        // Assert
        result.ErrorOrThrow().Code.ShouldBe(RunPublishingErrors.PermanentCode);
    }

    [Fact]
    public async Task WhenTheProviderAnswersServerError_FailsTransient()
    {
        // Arrange
        FakeHandler handler = new(HttpStatusCode.InternalServerError, "{}");
        GitHubHttpClient sut = BuildSut(handler);

        // Act
        Result<FiledIssue> result = await Create(sut);

        // Assert
        RunPublishingErrors.IsTransient(result.ErrorOrThrow()).ShouldBeTrue();
    }
}
