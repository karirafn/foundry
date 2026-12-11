using System.Net;
using System.Net.Http.Json;
using System.Text;

using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Accounts;
using Foundry.Modules.Monitoring.Features.Accounts.Tokens;
using Foundry.Modules.Monitoring.Infrastructure;
using Foundry.Modules.Monitoring.Infrastructure.GitHub;
using Foundry.Modules.Monitoring.Infrastructure.RateBudget;
using Foundry.Shared;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Modules.Monitoring.Endpoints.CreateAccountTests;

/// <summary>
/// A fine-grained token scoped to an organization still lists the user's public personal repositories, which
/// the token can read but not write. Creation must probe an organization repository and claim only that owner.
/// </summary>
public sealed class WhenTokenIsScopedToAnOrganization : IAsyncDisposable
{
    private const string ResolvedAccountName = "octocat";

    private const string ListingJson = """
        [
          { "full_name": "octocat/dotfiles", "private": false, "permissions": { "push": true } },
          { "full_name": "acme/app", "private": true, "permissions": { "push": true } }
        ]
        """;

    private readonly FoundryWebAppFactory _factory;
    private readonly HttpClient _client;
    private readonly OrganizationScopedTokenFakeHandler _gitHub = new();

    public WhenTokenIsScopedToAnOrganization()
    {
        _factory = FoundryWebAppFactory.WithOverrides(services =>
        {
            services.RemoveAll<IQueryHandler<ValidateToken.Query, ValidateToken.Response>>();
            services.AddScoped<IQueryHandler<ValidateToken.Query, ValidateToken.Response>>(
                _ => new TokenKeyedValidateTokenStub(new Dictionary<string, string>
                {
                    ["github_pat_org_scoped"] = ResolvedAccountName,
                }));

            services.RemoveAll<GitHubHttpClient>();
            services.AddSingleton(
                new GitHubHttpClient(
                    new HttpClient(_gitHub),
                    NullLogger<GitHubHttpClient>.Instance,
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
        _gitHub.Dispose();
    }

    [Fact]
    public async Task CreatesTheAccountClaimingOnlyTheOrganization()
    {
        // Arrange
        object body = new
        {
            providerType = "github",
            baseUrl = "https://github.com",
            token = "github_pat_org_scoped",
        };

        // Act
        HttpResponseMessage response = await _client.PostAsJsonAsync(
            new Uri("/api/accounts", UriKind.Relative),
            body,
            TestContext.Current.CancellationToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        CredentialCreationResult result = (await response.Content
            .ReadFromJsonAsync<CredentialCreationResult>(TestContext.Current.CancellationToken))
            .ShouldNotBeNull();

        using IServiceScope scope = _factory.Services.CreateScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
        Credential credential = (await dbContext.Set<Credential>()
            .Include(c => c.Namespaces)
            .FirstOrDefaultAsync(
                c => c.Id == CredentialId.From(result.Credential.Id),
                TestContext.Current.CancellationToken))
            .ShouldNotBeNull();
        credential.ShouldSatisfyAllConditions(
            () => credential.Namespaces.Select(ns => ns.Value).ShouldBe(["acme"]),
            () => _gitHub.ProbedPaths.ShouldNotBeEmpty(),
            () => _gitHub.ProbedPaths.ShouldAllBe(path => path.StartsWith("/repos/acme/app/", StringComparison.Ordinal)));
    }

    /// <summary>
    /// Answers as GitHub does for a token granted only <c>acme</c>: the personal repository refuses both the
    /// reach check and every write probe, the organization repository grants both.
    /// </summary>
    private sealed class OrganizationScopedTokenFakeHandler : DelegatingHandler
    {
        private readonly List<string> _probedPaths = [];

        public IReadOnlyList<string> ProbedPaths => _probedPaths;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            string path = request.RequestUri?.AbsolutePath ?? string.Empty;
            bool personal = path.StartsWith("/repos/octocat/", StringComparison.Ordinal);

            if (path.EndsWith("/collaborators", StringComparison.Ordinal))
            {
                return Respond(personal ? HttpStatusCode.Forbidden : HttpStatusCode.OK, "[]");
            }

            if (StaticListingFakeHandler.IsProbePost(request))
            {
                _probedPaths.Add(path);
                return Task.FromResult(new HttpResponseMessage(
                    personal ? HttpStatusCode.Forbidden : StaticListingFakeHandler.GrantedProbeStatus(request)));
            }

            if (StaticListingFakeHandler.GrantedReadProbeResponse(request) is { } readProbe)
            {
                _probedPaths.Add(path);
                return personal ? Respond(HttpStatusCode.Forbidden, "{}") : readProbe;
            }

            return Respond(HttpStatusCode.OK, ListingJson);
        }

        private static Task<HttpResponseMessage> Respond(HttpStatusCode statusCode, string body) =>
            Task.FromResult(new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            });
    }
}
