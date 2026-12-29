using System.Net;
using System.Net.Http.Json;

using Foundry.Modules.Monitoring.Contracts;

using Microsoft.AspNetCore.Mvc;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Modules.Monitoring.Endpoints.UpdateRepositoryTests;

public sealed class WhenPersonMergedPathsAreSet : IAsyncDisposable
{
    private readonly FoundryWebAppFactory _factory;
    private readonly HttpClient _client;

    public WhenPersonMergedPathsAreSet()
    {
        _factory = new FoundryWebAppFactory();
        _client = _factory.CreateClient();
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    private async Task<(Guid AccountId, Guid RepositoryId)> SeedAsync()
    {
        Guid accountId = await AccountSeeder.SeedGitHubAccountAsync(_factory, name: "My GitHub");
        Guid repositoryId = await RepositorySeeder.SeedRepositoryAsync(_factory, accountId, slug: "owner/repo");
        return (accountId, repositoryId);
    }

    private Task<HttpResponseMessage> SendAsync(Guid accountId, Guid repositoryId, object body) =>
        _client.PutAsJsonAsync(
            new Uri($"/api/accounts/{accountId}/repositories/{repositoryId}", UriKind.Relative),
            body,
            TestContext.Current.CancellationToken);

    private async Task<RepositorySummary> PutAsync(Guid accountId, Guid repositoryId, object body)
    {
        HttpResponseMessage response = await SendAsync(accountId, repositoryId, body);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<RepositorySummary>(TestContext.Current.CancellationToken))
            .ShouldNotBeNull();
    }

    [Fact]
    public async Task WhenGiven_RepositoryReportsTheNormalisedList()
    {
        // Arrange
        (Guid accountId, Guid repositoryId) = await SeedAsync();

        // Act
        RepositorySummary repository = await PutAsync(
            accountId,
            repositoryId,
            new { isActive = true, maxConcurrentWorkers = 1, personMergedPaths = new List<string> { "LICENSE ", "workers/roles/", "license" } });

        // Assert
        repository.PersonMergedPaths.ShouldBe(["LICENSE", "workers/roles/"]);
    }

    [Fact]
    public async Task WhenOmitted_TheListIsUnchanged()
    {
        // Arrange
        (Guid accountId, Guid repositoryId) = await SeedAsync();
        await PutAsync(accountId, repositoryId, new { isActive = true, maxConcurrentWorkers = 1, personMergedPaths = new List<string> { "LICENSE" } });

        // Act
        RepositorySummary repository = await PutAsync(accountId, repositoryId, new { isActive = true, maxConcurrentWorkers = 1 });

        // Assert
        repository.PersonMergedPaths.ShouldBe(["LICENSE"]);
    }

    [Fact]
    public async Task WhenEmpty_ClearsTheList()
    {
        // Arrange
        (Guid accountId, Guid repositoryId) = await SeedAsync();
        await PutAsync(accountId, repositoryId, new { isActive = true, maxConcurrentWorkers = 1, personMergedPaths = new List<string> { "LICENSE" } });

        // Act
        RepositorySummary repository = await PutAsync(
            accountId,
            repositoryId,
            new { isActive = true, maxConcurrentWorkers = 1, personMergedPaths = Array.Empty<string>() });

        // Assert
        repository.PersonMergedPaths.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenThereAreMoreThanFiftyEntries_RefusesWithBadRequest()
    {
        // Arrange
        (Guid accountId, Guid repositoryId) = await SeedAsync();
        string[] entries = Enumerable.Range(0, 51).Select(i => $"dir{i}/").ToArray();

        // Act
        HttpResponseMessage response = await SendAsync(
            accountId,
            repositoryId,
            new { isActive = true, maxConcurrentWorkers = 1, personMergedPaths = entries });

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        ProblemDetails problem = (await response.Content.ReadFromJsonAsync<ProblemDetails>(TestContext.Current.CancellationToken))
            .ShouldNotBeNull();
        problem.Detail.ShouldNotBeNull().ShouldContain("50");
    }

    [Fact]
    public async Task WhenAnEntryIsInvalid_SavesNothing()
    {
        // Arrange
        (Guid accountId, Guid repositoryId) = await SeedAsync();
        await PutAsync(accountId, repositoryId, new { isActive = true, maxConcurrentWorkers = 1, personMergedPaths = new List<string> { "LICENSE" } });
        await SendAsync(
            accountId,
            repositoryId,
            new { isActive = true, maxConcurrentWorkers = 3, reviewPullRequests = false, personMergedPaths = new List<string> { "../secrets" } });

        // Act
        RepositorySummary repository = await PutAsync(accountId, repositoryId, new { isActive = true, maxConcurrentWorkers = 1 });

        // Assert
        repository.ShouldSatisfyAllConditions(
            () => repository.PersonMergedPaths.ShouldBe(["LICENSE"]),
            () => repository.ReviewPullRequests.ShouldBeTrue());
    }
}
