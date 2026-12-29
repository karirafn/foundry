using System.Net;
using System.Net.Http.Json;

using Foundry.Modules.Monitoring.Contracts;

using Microsoft.AspNetCore.Mvc;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Modules.Monitoring.Endpoints.CreateRepositoryTests;

public sealed class WhenPersonMergedPathsAreGiven : IAsyncDisposable
{
    private readonly FoundryWebAppFactory _factory;
    private readonly HttpClient _client;

    public WhenPersonMergedPathsAreGiven()
    {
        _factory = new FoundryWebAppFactory();
        _client = _factory.CreateClient();
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    private Task<HttpResponseMessage> PostAsync(Guid accountId, object body) =>
        _client.PostAsJsonAsync(
            new Uri($"/api/accounts/{accountId}/repositories", UriKind.Relative),
            body,
            TestContext.Current.CancellationToken);

    private async Task<RepositorySummary> CreateAsync(Guid accountId, object body)
    {
        HttpResponseMessage response = await PostAsync(accountId, body);
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<CreateRepositoryResponse>(TestContext.Current.CancellationToken))
            .ShouldNotBeNull().Repository;
    }

    private async Task<RepositorySummary> ReloadAsync(Guid accountId, Guid repositoryId)
    {
        // An update that omits the list reloads the stored row and leaves the list unchanged.
        HttpResponseMessage response = await _client.PutAsJsonAsync(
            new Uri($"/api/accounts/{accountId}/repositories/{repositoryId}", UriKind.Relative),
            new { isActive = true, maxConcurrentWorkers = 1 },
            TestContext.Current.CancellationToken);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<RepositorySummary>(TestContext.Current.CancellationToken))
            .ShouldNotBeNull();
    }

    [Fact]
    public async Task WhenOmitted_TheListIsEmpty()
    {
        // Arrange
        Guid accountId = await AccountSeeder.SeedGitHubAccountAsync(_factory, name: "My GitHub");

        // Act
        RepositorySummary repository = await CreateAsync(accountId, new { slug = "owner/repo" });

        // Assert
        repository.PersonMergedPaths.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenGiven_StoresTheNormalisedList()
    {
        // Arrange
        Guid accountId = await AccountSeeder.SeedGitHubAccountAsync(_factory, name: "My GitHub");
        RepositorySummary created = await CreateAsync(
            accountId,
            new { slug = "owner/repo", personMergedPaths = new List<string> { " workers/roles/ ", "", "LICENSE", "Workers/Roles/" } });

        // Act
        RepositorySummary repository = await ReloadAsync(accountId, created.Id);

        // Assert
        repository.PersonMergedPaths.ShouldBe(["workers/roles/", "LICENSE"]);
    }

    [Fact]
    public async Task WhenAnEntryIsInvalid_RefusesWithBadRequestNamingTheEntry()
    {
        // Arrange
        Guid accountId = await AccountSeeder.SeedGitHubAccountAsync(_factory, name: "My GitHub");

        // Act
        HttpResponseMessage response = await PostAsync(
            accountId,
            new { slug = "owner/repo", personMergedPaths = new List<string> { "LICENSE", "workers/*.sh" } });

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        ProblemDetails problem = (await response.Content.ReadFromJsonAsync<ProblemDetails>(TestContext.Current.CancellationToken))
            .ShouldNotBeNull();
        problem.Detail.ShouldNotBeNull().ShouldContain("'workers/*.sh'");
    }

    [Fact]
    public async Task WhenAnEntryIsInvalid_SavesNothing()
    {
        // Arrange
        Guid accountId = await AccountSeeder.SeedGitHubAccountAsync(_factory, name: "My GitHub");
        await PostAsync(accountId, new { slug = "owner/repo", personMergedPaths = new List<string> { "/LICENSE" } });

        // Act
        RepositorySummary repository = await CreateAsync(accountId, new { slug = "owner/repo" });

        // Assert
        repository.Position.ShouldBe(0);
    }
}
