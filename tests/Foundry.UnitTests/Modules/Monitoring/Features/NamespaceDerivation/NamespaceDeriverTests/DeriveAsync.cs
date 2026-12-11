using System.Net;
using System.Text;

using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.NamespaceDerivation;
using Foundry.Modules.Monitoring.Infrastructure;
using Foundry.Modules.Monitoring.Infrastructure.GitLab;
using Foundry.Modules.Monitoring.Infrastructure.GitHub;
using Foundry.Modules.Monitoring.Infrastructure.RateBudget;
using Foundry.Shared;
using Foundry.Testing;

using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Features.NamespaceDerivation.NamespaceDeriverTests;

public sealed class DeriveAsync
{
    private const string GitHubListingJson = """
        [
          { "full_name": "octocat/repo-a", "private": false, "permissions": { "push": true } },
          { "full_name": "octocat/repo-b", "private": true,  "permissions": { "push": true } }
        ]
        """;

    private static GitHubCredential BuildGitHubCredential(string token = "ghp_test")
    {
        BaseUrl baseUrl = BaseUrl.Create("https://github.com").ValueOrThrow();
        return GitHubCredential.Create(AccountName.Create("octocat").ValueOrThrow(), new IssuedToken(token, new TokenExpiry.NotChecked()), baseUrl);
    }

    private static NamespaceDeriver BuildSut(HttpClient gitHubClient, HttpClient? gitLabClient = null)
    {
        GitHubHttpClient gh = new(gitHubClient, NullLogger<GitHubHttpClient>.Instance, new DefaultBranchCache(new MemoryCache(Options.Create(new MemoryCacheOptions()))), new InMemoryProviderRateBudget(), TimeProvider.System);
        GitLabHttpClient gl = new(gitLabClient ?? new HttpClient(new NotCalledHandler()), NullLogger<GitLabHttpClient>.Instance, new DefaultBranchCache(new MemoryCache(Options.Create(new MemoryCacheOptions()))), new InMemoryProviderRateBudget(), TimeProvider.System);
        return new NamespaceDeriver(gh, gl, NullLogger<NamespaceDeriver>.Instance);
    }

    [Fact]
    public async Task RawToken_WhenGitHubListingSucceeds_ReturnsDerivedWithNamespaces()
    {
        // Arrange
        Uri apiBaseUrl = new("https://api.github.com/");
        HttpClient httpClient = new(new StaticJsonHandler(HttpStatusCode.OK, GitHubListingJson));
        NamespaceDeriver sut = BuildSut(httpClient);

        // Act
        NamespaceDerivationOutcome outcome = await sut.DeriveAsync(
            apiBaseUrl,
            token: "ghp_test",
            isGitLab: false,
            CancellationToken.None);

        // Assert
        NamespaceDerivationOutcome.Derived derived = outcome.ShouldBeOfType<NamespaceDerivationOutcome.Derived>();
        derived.Namespaces.Count.ShouldBe(1);
        derived.Namespaces.ShouldContain(ns => ns.Value == "octocat");
    }

    private const string MixedOwnerListingJson = """
        [
          { "full_name": "octocat/dotfiles", "private": false, "permissions": { "push": true } },
          { "full_name": "octocat/blog", "private": false, "permissions": { "push": true } },
          { "full_name": "acme/readonly", "private": true, "permissions": { "push": false } },
          { "full_name": "acme/unselected", "private": true, "permissions": { "push": true } },
          { "full_name": "acme/app", "private": true, "permissions": { "push": true } },
          { "full_name": "acme/later", "private": true, "permissions": { "push": true } }
        ]
        """;

    private static Infrastructure.FakeHandler MixedOwnerHandler() =>
        new Infrastructure.FakeHandler(HttpStatusCode.Forbidden, "{}")
            .WithRoute("/user/repos", HttpStatusCode.OK, MixedOwnerListingJson)
            .WithRoute("/repos/acme/app/collaborators", HttpStatusCode.OK, "[]")
            .WithRoute("/repos/acme/later/collaborators", HttpStatusCode.OK, "[]");

    private static Task<NamespaceDerivationOutcome> DeriveGitHubAsync(NamespaceDeriver sut) =>
        sut.DeriveAsync(new Uri("https://api.github.com/"), token: "github-token", isGitLab: false, CancellationToken.None);

    [Fact]
    public async Task GitHub_WhenOrganizationTokenListsPublicPersonalReposFirst_ClaimsOnlyTheFirstReachedRepositorysOwner()
    {
        // Arrange
        NamespaceDeriver sut = BuildSut(new HttpClient(MixedOwnerHandler()));

        // Act
        NamespaceDerivationOutcome outcome = await DeriveGitHubAsync(sut);

        // Assert
        NamespaceDerivationOutcome.Derived derived = outcome.ShouldBeOfType<NamespaceDerivationOutcome.Derived>();
        derived.Namespaces.Select(ns => ns.Value).ShouldBe(["acme"]);
        derived.WritableRepositories.Select(r => r.Slug).ShouldBe(["acme/app"]);
    }

    [Fact]
    public async Task GitHub_ChecksPushableRepositoriesInListingOrderAndStopsAtTheFirstReachedOne()
    {
        // Arrange
        Infrastructure.FakeHandler handler = MixedOwnerHandler();
        NamespaceDeriver sut = BuildSut(new HttpClient(handler));

        // Act
        await DeriveGitHubAsync(sut);

        // Assert
        handler.AllRequests
            .Select(r => r.RequestUri!.PathAndQuery)
            .Where(path => path.Contains("/collaborators", StringComparison.Ordinal))
            .ShouldBe([
                "/repos/octocat/dotfiles/collaborators?per_page=1",
                "/repos/octocat/blog/collaborators?per_page=1",
                "/repos/acme/unselected/collaborators?per_page=1",
                "/repos/acme/app/collaborators?per_page=1",
            ]);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task GitHub_WhenNoListedRepositoryIsReached_ReturnsDerivedWithNothing(HttpStatusCode refusal)
    {
        // Arrange
        Infrastructure.FakeHandler handler = new Infrastructure.FakeHandler(refusal, "{}")
            .WithRoute("/user/repos", HttpStatusCode.OK, MixedOwnerListingJson);
        NamespaceDeriver sut = BuildSut(new HttpClient(handler));

        // Act
        NamespaceDerivationOutcome outcome = await DeriveGitHubAsync(sut);

        // Assert
        NamespaceDerivationOutcome.Derived derived = outcome.ShouldBeOfType<NamespaceDerivationOutcome.Derived>();
        derived.Namespaces.ShouldBeEmpty();
        derived.WritableRepositories.ShouldBeEmpty();
    }

    [Fact]
    public async Task GitHub_WhenAReachCheckIsRateLimited_ReturnsUnavailable()
    {
        // Arrange
        Infrastructure.FakeHandler handler = MixedOwnerHandler();
        handler.ResponseHeaders["X-RateLimit-Remaining"] = "0";
        NamespaceDeriver sut = BuildSut(new HttpClient(handler));

        // Act
        NamespaceDerivationOutcome outcome = await DeriveGitHubAsync(sut);

        // Assert
        outcome.ShouldBeOfType<NamespaceDerivationOutcome.Unavailable>();
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task GitHub_WhenAReachCheckAnswersAnUnexpectedStatus_ReturnsUnavailable(HttpStatusCode statusCode)
    {
        // Arrange
        Infrastructure.FakeHandler handler = new Infrastructure.FakeHandler(HttpStatusCode.OK, "[]")
            .WithRoute("/user/repos", HttpStatusCode.OK, MixedOwnerListingJson)
            .WithRoute("/repos/octocat/blog/collaborators", statusCode, "{}")
            .WithRoute("/repos/octocat/dotfiles/collaborators", HttpStatusCode.Forbidden, "{}");
        NamespaceDeriver sut = BuildSut(new HttpClient(handler));

        // Act
        NamespaceDerivationOutcome outcome = await DeriveGitHubAsync(sut);

        // Assert
        outcome.ShouldBeOfType<NamespaceDerivationOutcome.Unavailable>();
    }

    [Fact]
    public async Task GitHub_WhenAReachCheckRequestFails_ReturnsUnavailable()
    {
        // Arrange
        Infrastructure.FakeHandler handler = MixedOwnerHandler()
            .WithThrowingRoute("/collaborators", () => new HttpRequestException("connection reset"));
        NamespaceDeriver sut = BuildSut(new HttpClient(handler));

        // Act
        NamespaceDerivationOutcome outcome = await DeriveGitHubAsync(sut);

        // Assert
        outcome.ShouldBeOfType<NamespaceDerivationOutcome.Unavailable>();
    }

    private const string GitLabSelfJson = """
        { "scopes": ["granular"], "expires_at": null, "granular_scopes": [
          { "access": "selected_memberships", "permissions": ["read_project"], "project_id": 5, "group_id": null } ] }
        """;

    private const string GitLabProjectJson = """
        { "path_with_namespace": "gitlab-user/project-a", "visibility": "public",
          "permissions": { "project_access": { "access_level": 40 }, "group_access": null } }
        """;

    [Fact]
    public async Task RawToken_WhenGitLabListingSucceeds_ReturnsDerivedWithNamespaces()
    {
        // Arrange
        Uri apiBaseUrl = new("https://gitlab.com/");
        HttpClient gitLabClient = new(new Infrastructure.FakeHandler(HttpStatusCode.OK, GitLabProjectJson)
            .WithRoute("personal_access_tokens/self", HttpStatusCode.OK, GitLabSelfJson));
        NamespaceDeriver sut = BuildSut(new HttpClient(new NotCalledHandler()), gitLabClient);

        // Act
        NamespaceDerivationOutcome outcome = await sut.DeriveAsync(
            apiBaseUrl,
            token: "glpat-test",
            isGitLab: true,
            CancellationToken.None);

        // Assert
        NamespaceDerivationOutcome.Derived derived = outcome.ShouldBeOfType<NamespaceDerivationOutcome.Derived>();
        derived.Namespaces.Count.ShouldBe(1);
        derived.Namespaces.ShouldContain(ns => ns.Value == "gitlab-user");
    }

    [Fact]
    public async Task RawToken_WhenListingResultIsFailure_ReturnsUnavailable()
    {
        // Arrange
        Uri apiBaseUrl = new("https://api.github.com/");
        HttpClient httpClient = new(new StaticJsonHandler(HttpStatusCode.Unauthorized, "{}"));
        NamespaceDeriver sut = BuildSut(httpClient);

        // Act
        NamespaceDerivationOutcome outcome = await sut.DeriveAsync(
            apiBaseUrl,
            token: "ghp_bad",
            isGitLab: false,
            CancellationToken.None);

        // Assert
        outcome.ShouldBeOfType<NamespaceDerivationOutcome.Unavailable>();
    }

    [Fact]
    public async Task WhenListingSucceeds_ReturnsDerivedWithNamespaces()
    {
        // Arrange
        GitHubCredential credential = BuildGitHubCredential();
        HttpClient httpClient = new(new StaticJsonHandler(HttpStatusCode.OK, GitHubListingJson));
        NamespaceDeriver sut = BuildSut(httpClient);

        // Act
        NamespaceDerivationOutcome outcome = await sut.DeriveAsync(credential, CancellationToken.None);

        // Assert
        NamespaceDerivationOutcome.Derived derived = outcome.ShouldBeOfType<NamespaceDerivationOutcome.Derived>();
        derived.Namespaces.Count.ShouldBe(1);
        derived.Namespaces.ShouldContain(ns => ns.Value == "octocat");
    }

    [Fact]
    public async Task WhenListingResultIsFailure_ReturnsUnavailable()
    {
        // Arrange
        GitHubCredential credential = BuildGitHubCredential();
        HttpClient httpClient = new(new StaticJsonHandler(HttpStatusCode.Unauthorized, "{}"));
        NamespaceDeriver sut = BuildSut(httpClient);

        // Act
        NamespaceDerivationOutcome outcome = await sut.DeriveAsync(credential, CancellationToken.None);

        // Assert
        outcome.ShouldBeOfType<NamespaceDerivationOutcome.Unavailable>();
    }

    [Fact]
    public async Task WhenListingThrowsNonCancellation_ReturnsUnavailable()
    {
        // Arrange
        GitHubCredential credential = BuildGitHubCredential();
        HttpClient httpClient = new(new ThrowingHandler(new HttpRequestException("network error")));
        NamespaceDeriver sut = BuildSut(httpClient);

        // Act
        NamespaceDerivationOutcome outcome = await sut.DeriveAsync(credential, CancellationToken.None);

        // Assert
        outcome.ShouldBeOfType<NamespaceDerivationOutcome.Unavailable>();
    }

    [Fact]
    public async Task WhenListingThrowsOperationCanceled_PropagatesException()
    {
        // Arrange
        GitHubCredential credential = BuildGitHubCredential();
        using CancellationTokenSource cts = new();
        await cts.CancelAsync();
        HttpClient httpClient = new(new ThrowingHandler(new OperationCanceledException(cts.Token)));
        NamespaceDeriver sut = BuildSut(httpClient);

        // Act & Assert
        await Should.ThrowAsync<OperationCanceledException>(
            () => sut.DeriveAsync(credential, cts.Token));
    }

    [Fact]
    public async Task WhenCredentialHasNoToken_ReturnsUnavailable()
    {
        // Arrange
        BaseUrl baseUrl = BaseUrl.Create("https://github.com").ValueOrThrow();
        GitHubCredential credential = GitHubCredential.Create(AccountName.Create("octocat").ValueOrThrow(), token: null, baseUrl);
        NamespaceDeriver sut = BuildSut(new HttpClient(new NotCalledHandler()));

        // Act
        NamespaceDerivationOutcome outcome = await sut.DeriveAsync(credential, CancellationToken.None);

        // Assert
        outcome.ShouldBeOfType<NamespaceDerivationOutcome.Unavailable>();
    }

    [Fact]
    public async Task WhenCredentialTokenIsUnreadable_ReturnsUnavailableWithoutCallingHttpClient()
    {
        // Arrange
        BaseUrl baseUrl = BaseUrl.Create("https://github.com").ValueOrThrow();
        GitHubCredential credential = GitHubCredential.CreateWithUnreadableToken(AccountName.Create("octocat").ValueOrThrow(), baseUrl);
        NamespaceDeriver sut = BuildSut(new HttpClient(new NotCalledHandler()));

        // Act
        NamespaceDerivationOutcome outcome = await sut.DeriveAsync(credential, CancellationToken.None);

        // Assert — unreadable token short-circuits before any HTTP call
        outcome.ShouldBeOfType<NamespaceDerivationOutcome.Unavailable>();
    }

    [Fact]
    public async Task WhenCredentialTokenIsInvalid_ReturnsUnavailableWithoutCallingHttpClient()
    {
        // Arrange
        BaseUrl baseUrl = BaseUrl.Create("https://github.com").ValueOrThrow();
        GitHubCredential credential = GitHubCredential.Create(AccountName.Create("octocat").ValueOrThrow(), new IssuedToken(string.Concat("ghp_", "rejected"), new TokenExpiry.NotChecked()), baseUrl);
        credential.MarkTokenInvalid(new DateTimeOffset(2026, 11, 14, 12, 0, 0, TimeSpan.Zero));
        NamespaceDeriver sut = BuildSut(new HttpClient(new NotCalledHandler()));

        // Act
        NamespaceDerivationOutcome outcome = await sut.DeriveAsync(credential, CancellationToken.None);

        // Assert
        outcome.ShouldBeOfType<NamespaceDerivationOutcome.Unavailable>();
    }
    private sealed class StaticJsonHandler(HttpStatusCode statusCode, string json) : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            HttpResponseMessage response = new(statusCode)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
            return Task.FromResult(response);
        }
    }

    private sealed class ThrowingHandler(Exception exception) : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) => Task.FromException<HttpResponseMessage>(exception);
    }

    private sealed class NotCalledHandler : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            throw new InvalidOperationException("HTTP client should not have been called.");
    }
}
