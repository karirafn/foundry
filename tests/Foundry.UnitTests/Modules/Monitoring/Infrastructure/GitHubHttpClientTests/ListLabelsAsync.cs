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

public sealed class ListLabelsAsync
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

    private static string LabelsJson(IEnumerable<string> names) =>
        "[" + string.Join(',', names.Select(name => $$"""{ "name": "{{name}}" }""")) + "]";

    [Fact]
    public async Task WhenOnePageIsNotFull_ReturnsItsLabelNamesFromOneRequest()
    {
        // Arrange
        SequentialFakeHandler handler = new([(HttpStatusCode.OK, LabelsJson(["foundry", "feature"]))]);
        GitHubHttpClient sut = BuildSut(handler);

        // Act
        Result<IReadOnlyList<string>> result = await sut.ListLabelsAsync(ValidBaseUrl, ValidSlug, ValidToken, CancellationToken.None);

        // Assert
        result.ShouldSatisfyAllConditions(
            () => result.ValueOrThrow().ShouldBe(["foundry", "feature"]),
            () => handler.Requests.Single().RequestUri!.PathAndQuery.ShouldBe("/repos/owner/repo/labels?per_page=100&page=1"));
    }

    [Fact]
    public async Task WhenTheFirstPageIsFull_ReadsTheNextPage()
    {
        // Arrange
        string[] firstPage = [.. Enumerable.Range(1, 100).Select(index => $"label-{index}")];
        SequentialFakeHandler handler = new(
        [
            (HttpStatusCode.OK, LabelsJson(firstPage)),
            (HttpStatusCode.OK, LabelsJson(["foundry"])),
        ]);
        GitHubHttpClient sut = BuildSut(handler);

        // Act
        Result<IReadOnlyList<string>> result = await sut.ListLabelsAsync(ValidBaseUrl, ValidSlug, ValidToken, CancellationToken.None);

        // Assert
        result.ShouldSatisfyAllConditions(
            () => result.ValueOrThrow().Count.ShouldBe(101),
            () => result.ValueOrThrow().ShouldContain("foundry"),
            () => handler.Requests[1].RequestUri!.Query.ShouldBe("?per_page=100&page=2"));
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
        Result<IReadOnlyList<string>> result = await sut.ListLabelsAsync(ValidBaseUrl, ValidSlug, ValidToken, CancellationToken.None);

        // Assert
        result.ErrorOrThrow().Code.ShouldBe(RunPublishingErrors.RefusedCode);
    }

    [Fact]
    public async Task WhenTheProviderAnswersServerError_FailsTransient()
    {
        // Arrange
        FakeHandler handler = new(HttpStatusCode.BadGateway, "{}");
        GitHubHttpClient sut = BuildSut(handler);

        // Act
        Result<IReadOnlyList<string>> result = await sut.ListLabelsAsync(ValidBaseUrl, ValidSlug, ValidToken, CancellationToken.None);

        // Assert
        RunPublishingErrors.IsTransient(result.ErrorOrThrow()).ShouldBeTrue();
    }

    [Fact]
    public async Task WhenTheResponseIsNotJson_FailsTransient()
    {
        // Arrange
        FakeHandler handler = new(HttpStatusCode.OK, "<html>");
        GitHubHttpClient sut = BuildSut(handler);

        // Act
        Result<IReadOnlyList<string>> result = await sut.ListLabelsAsync(ValidBaseUrl, ValidSlug, ValidToken, CancellationToken.None);

        // Assert
        RunPublishingErrors.IsTransient(result.ErrorOrThrow()).ShouldBeTrue();
    }

    [Fact]
    public async Task WhenTheBaseUrlIsNotHttps_FailsPermanentWithoutCallingTheProvider()
    {
        // Arrange
        FakeHandler handler = new(HttpStatusCode.OK, "[]");
        GitHubHttpClient sut = BuildSut(handler);

        // Act
        Result<IReadOnlyList<string>> result = await sut.ListLabelsAsync(
            new Uri("http://api.github.com"), ValidSlug, ValidToken, CancellationToken.None);

        // Assert
        result.ShouldSatisfyAllConditions(
            () => result.ErrorOrThrow().Code.ShouldBe(RunPublishingErrors.PermanentCode),
            () => handler.AllRequests.ShouldBeEmpty());
    }
}
