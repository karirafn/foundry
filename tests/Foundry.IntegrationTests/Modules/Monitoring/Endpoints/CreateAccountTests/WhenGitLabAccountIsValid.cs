using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;

using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Features.Accounts;
using Foundry.Modules.Monitoring.Features.Accounts.Tokens;
using Foundry.Modules.Monitoring.Infrastructure;
using Foundry.Modules.Monitoring.Infrastructure.GitLab;
using Foundry.Modules.Monitoring.Infrastructure.RateBudget;
using Foundry.Modules.Settings.Domain.Entities;
using Foundry.Shared;
using Foundry.WebApi.Persistence;

using Microsoft.AspNetCore.Mvc;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Modules.Monitoring.Endpoints.CreateAccountTests;

public sealed class WhenGitLabAccountIsValid : IAsyncDisposable
{
    private const string ResolvedAccountName = "gitlab-user";

    private readonly FoundryWebAppFactory _factory;
    private readonly HttpClient _client;

    public WhenGitLabAccountIsValid()
    {
        ValidateToken.Response validResponse = new(
            Kind: ValidateToken.Kinds.Authenticated,
            AccountName: ResolvedAccountName,
            MissingScopes: [],
            DetectedProvider: null,
                Expiry: new TokenExpiry.NotChecked(),
                TokenExpiry: new TokenExpirySummary("notChecked", null),
                WrongKind: null,
                NotAllowed: [],
                BroadReach: []);

        _factory = FoundryWebAppFactory.WithOverrides(services =>
        {
            services.RemoveAll<IQueryHandler<ValidateToken.Query, ValidateToken.Response>>();
            services.AddScoped<IQueryHandler<ValidateToken.Query, ValidateToken.Response>>(
                _ => new StubValidateTokenHandler(Result<ValidateToken.Response>.Ok(validResponse)));

            // Namespace derivation lists the token's projects; answer as GitLab does for a token granted one project.
            services.RemoveAll<GitLabHttpClient>();
            services.AddSingleton(
                new GitLabHttpClient(
                    new HttpClient(new OneProjectGitLabFakeHandler()),
                    NullLogger<GitLabHttpClient>.Instance,
                    new DefaultBranchCache(new MemoryCache(Options.Create(new MemoryCacheOptions()))),
                    new InMemoryProviderRateBudget(),
                    TimeProvider.System));
        });
        _client = _factory.CreateClient();
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    private async Task SeedAllowedHostAsync(string host)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();

        GlobalSettings settings = GlobalSettings.Create();
        settings.UpdateAllowedProviderHosts([host]);
        dbContext.Set<GlobalSettings>().Add(settings);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ReturnsCreatedWithCredentialSummary()
    {
        // Arrange
        object body = new
        {
            providerType = "gitlab",
            baseUrl = "https://gitlab.com",
            token = "glpat_test_token",
        };

        // Act
        HttpResponseMessage response = await _client.PostAsJsonAsync(
            new Uri("/api/accounts", UriKind.Relative),
            body,
            TestContext.Current.CancellationToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        CredentialCreationResult? result = await response.Content
            .ReadFromJsonAsync<CredentialCreationResult>(TestContext.Current.CancellationToken);
        result.ShouldNotBeNull();
        CredentialSummary account = result.Credential;
        account.ShouldSatisfyAllConditions(
            () => account.Name.ShouldBe(ResolvedAccountName),
            () => account.ProviderType.ShouldBe("gitlab"),
            () => account.BaseUrl.ShouldBe("https://gitlab.com/"),
            () => account.HasToken.ShouldBeTrue());
    }

    [Fact]
    public async Task WhenProviderTypeIsMixedCase_ReturnsCreated()
    {
        // Arrange
        object body = new
        {
            providerType = "GitLab",
            baseUrl = "https://gitlab.com",
            token = "glpat_test_token",
        };

        // Act
        HttpResponseMessage response = await _client.PostAsJsonAsync(
            new Uri("/api/accounts", UriKind.Relative),
            body,
            TestContext.Current.CancellationToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    /// <summary>
    /// AC#4: a self-hosted host must appear in the operator allowlist before account creation
    /// is permitted. This test proves the full end-to-end path: seed the allowlist entry via
    /// GlobalSettings, then create the account. DNS for *.example.com is NXDOMAIN so
    /// SystemHostAddressResolver returns [] and the DNS-to-private check passes.
    /// </summary>
    [Fact]
    public async Task WhenSelfHosted_AndHostIsAllowlisted_ReturnsCreatedWithCorrectBaseUrl()
    {
        // Arrange
        await SeedAllowedHostAsync("gitlab.example.com");

        object body = new
        {
            providerType = "gitlab",
            baseUrl = "https://gitlab.example.com",
            token = "glpat_test_token",
        };

        // Act
        HttpResponseMessage response = await _client.PostAsJsonAsync(
            new Uri("/api/accounts", UriKind.Relative),
            body,
            TestContext.Current.CancellationToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        CredentialCreationResult? result = await response.Content
            .ReadFromJsonAsync<CredentialCreationResult>(TestContext.Current.CancellationToken);
        result.ShouldNotBeNull();
        result.Credential.BaseUrl.ShouldBe("https://gitlab.example.com/");
    }

    /// <summary>
    /// AC#4 negative path: a self-hosted host NOT in the operator allowlist must be
    /// rejected with 400 before any provider call is made.
    /// </summary>
    [Fact]
    public async Task WhenSelfHosted_AndHostIsNotAllowlisted_ReturnsBadRequestWithHostMessage()
    {
        // Arrange — no GlobalSettings row means empty allowlist
        object body = new
        {
            providerType = "gitlab",
            baseUrl = "https://gitlab.example.com",
            token = "glpat_test_token",
        };

        // Act
        HttpResponseMessage response = await _client.PostAsJsonAsync(
            new Uri("/api/accounts", UriKind.Relative),
            body,
            TestContext.Current.CancellationToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        MediaTypeHeaderValue contentType = response.Content.Headers.ContentType.ShouldNotBeNull();
        contentType.MediaType.ShouldBe("application/problem+json");
        ProblemDetails problem = (await response.Content
            .ReadFromJsonAsync<ProblemDetails>(TestContext.Current.CancellationToken))
            .ShouldNotBeNull();
        string detail = problem.Detail.ShouldNotBeNull();
        problem.ShouldSatisfyAllConditions(
            () => problem.Type.ShouldEndWith("ProviderHost.NotAllowed"),
            () => detail.ShouldNotBeNullOrEmpty());
        detail.ShouldContain("gitlab.example.com");
    }

    private sealed class OneProjectGitLabFakeHandler : DelegatingHandler
    {
        private const string SelfJson = """
            { "scopes": ["granular"], "expires_at": null, "granular_scopes": [
              { "access": "selected_memberships", "permissions": ["read_project"], "project_id": 5, "group_id": null } ] }
            """;

        private const string ProjectJson = """
            { "path_with_namespace": "gitlab-user/project-a", "visibility": "private",
              "permissions": { "project_access": { "access_level": 40 }, "group_access": null } }
            """;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            string path = request.RequestUri?.AbsolutePath ?? string.Empty;
            string body = path.EndsWith("/personal_access_tokens/self", StringComparison.Ordinal) ? SelfJson : ProjectJson;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            });
        }
    }

    private sealed class StubValidateTokenHandler(Result<ValidateToken.Response> result)
        : IQueryHandler<ValidateToken.Query, ValidateToken.Response>
    {
        public Task<Result<ValidateToken.Response>> HandleAsync(
            ValidateToken.Query query,
            CancellationToken cancellationToken) =>
            Task.FromResult(result);
    }
}
