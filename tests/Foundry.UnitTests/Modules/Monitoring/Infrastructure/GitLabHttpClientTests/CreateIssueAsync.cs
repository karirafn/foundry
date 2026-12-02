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

public sealed class CreateIssueAsync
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

    private const string CreatedJson = """
        { "iid": 12, "web_url": "https://gitlab.com/group/project/-/issues/12", "description": "b", "labels": ["feature"] }
        """;

    private static Task<Result<FiledIssue>> Create(GitLabHttpClient sut) =>
        sut.CreateIssueAsync(ValidBaseUrl, ValidSlug, "Title", "Body", ["foundry", "feature"], ValidToken, CancellationToken.None);

    [Fact]
    public async Task WhenCreated_PostsTitleDescriptionAndCommaSeparatedLabelsToTheIssuesEndpoint()
    {
        // Arrange
        FakeHandler handler = new(HttpStatusCode.Created, CreatedJson);
        GitLabHttpClient sut = BuildSut(handler);

        // Act
        await Create(sut);

        // Assert
        handler.ShouldSatisfyAllConditions(
            () => handler.LastRequest!.Method.ShouldBe(HttpMethod.Post),
            () => handler.LastRequest!.RequestUri!.AbsoluteUri.ShouldBe($"{ProjectUrl}/issues"),
            () => handler.LastRequestBody.ShouldBe("""{"title":"Title","description":"Body","labels":"foundry,feature"}"""));
    }

    [Fact]
    public async Task WhenCreated_ReturnsTheIidUrlAndTheLabelsTheResponseCarries()
    {
        // Arrange
        FakeHandler handler = new(HttpStatusCode.Created, CreatedJson);
        GitLabHttpClient sut = BuildSut(handler);

        // Act
        Result<FiledIssue> result = await Create(sut);

        // Assert
        result.ValueOrThrow().ShouldSatisfyAllConditions(
            issue => issue.Number.ShouldBe(12),
            issue => issue.Url.ShouldBe("https://gitlab.com/group/project/-/issues/12"),
            issue => issue.Labels.ShouldBe(["feature"]));
    }

    [Fact]
    public async Task WhenTheResponseCarriesNoIid_FailsTransient()
    {
        // Arrange
        FakeHandler handler = new(HttpStatusCode.Created, """{ "web_url": "https://gitlab.com/group/project/-/issues/12" }""");
        GitLabHttpClient sut = BuildSut(handler);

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
        FakeHandler handler = new(statusCode, """{ "message": "403 Forbidden" }""");
        GitLabHttpClient sut = BuildSut(handler);

        // Act
        Result<FiledIssue> result = await Create(sut);

        // Assert
        result.ErrorOrThrow().Code.ShouldBe(RunPublishingErrors.RefusedCode);
    }

    [Fact]
    public async Task WhenForbiddenByRateLimit_FailsTransient()
    {
        // Arrange
        FakeHandler handler = new(HttpStatusCode.Forbidden, "{}");
        handler.ResponseHeaders["RateLimit-Remaining"] = "0";
        GitLabHttpClient sut = BuildSut(handler);

        // Act
        Result<FiledIssue> result = await Create(sut);

        // Assert
        RunPublishingErrors.IsTransient(result.ErrorOrThrow()).ShouldBeTrue();
    }

    [Fact]
    public async Task WhenUnauthorized_FailsRejected()
    {
        // Arrange
        FakeHandler handler = new(HttpStatusCode.Unauthorized, """{ "message": "401 Unauthorized" }""");
        GitLabHttpClient sut = BuildSut(handler);

        // Act
        Result<FiledIssue> result = await Create(sut);

        // Assert
        result.ErrorOrThrow().Code.ShouldBe(RunPublishingErrors.RejectedCode);
    }

    [Fact]
    public async Task WhenBadRequest_FailsPermanent()
    {
        // Arrange
        FakeHandler handler = new(HttpStatusCode.BadRequest, """{ "message": "title is missing" }""");
        GitLabHttpClient sut = BuildSut(handler);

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
        GitLabHttpClient sut = BuildSut(handler);

        // Act
        Result<FiledIssue> result = await Create(sut);

        // Assert
        RunPublishingErrors.IsTransient(result.ErrorOrThrow()).ShouldBeTrue();
    }
}
