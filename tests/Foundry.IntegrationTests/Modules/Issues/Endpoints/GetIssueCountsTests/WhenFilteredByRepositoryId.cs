using System.Net;
using System.Net.Http.Json;

using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Modules.Issues.Endpoints.GetIssueCountsTests;

public sealed class WhenFilteredByRepositoryId : IAsyncDisposable
{
    private readonly FoundryWebAppFactory _factory;
    private readonly HttpClient _client;

    public WhenFilteredByRepositoryId()
    {
        _factory = new FoundryWebAppFactory();
        _client = _factory.CreateClient();
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    private async Task SeedDetectedIssueAsync(MonitoredRepositoryId repositoryId, int issueNumber)
    {
        // No POST endpoint exists for issues — seeding directly through DbContext.
        using IServiceScope scope = _factory.Services.CreateScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();

        DetectedIssue issue = new IssueBuilder()
            .WithMonitoredRepositoryId(repositoryId)
            .WithIssueNumber(issueNumber)
            .WithTitle($"Issue {issueNumber}")
            .WithLabels([])
            .Detected();

        dbContext.Set<Issue>().Add(issue);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private async Task SeedCompletedIssueAsync(MonitoredRepositoryId repositoryId, int issueNumber)
    {
        // No POST endpoint exists for issues — seeding directly through DbContext.
        // Walk the state machine chain to reach CompletedIssue.
        using IServiceScope scope = _factory.Services.CreateScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();

        CompletedIssue completed = new IssueBuilder()
            .WithMonitoredRepositoryId(repositoryId)
            .WithIssueNumber(issueNumber)
            .WithTitle($"Issue {issueNumber}")
            .WithLabels([])
            .WithBranchName("feat/42-thing")
            .WithPullRequestUrl("https://github.com/owner/repo/pull/1")
            .WithFeedbackCutoffAt(DateTimeOffset.UtcNow.AddDays(1))
            .Completed();

        dbContext.Set<Issue>().Add(completed);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ReturnsCountsOnlyForSpecifiedRepository()
    {
        // Arrange — seed 2 detected in targetRepo, 1 completed in otherRepo
        MonitoredRepositoryId targetRepo = MonitoredRepositoryId.New();
        MonitoredRepositoryId otherRepo = MonitoredRepositoryId.New();

        await SeedDetectedIssueAsync(targetRepo, issueNumber: 1);
        await SeedDetectedIssueAsync(targetRepo, issueNumber: 2);
        await SeedCompletedIssueAsync(otherRepo, issueNumber: 3);

        // Act
        HttpResponseMessage response = await _client.GetAsync(
            new Uri($"/api/issues/counts?repositoryId={targetRepo.Value}", UriKind.Relative),
            TestContext.Current.CancellationToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        IssueStateCounts? counts = await response.Content.ReadFromJsonAsync<IssueStateCounts>(
            TestContext.Current.CancellationToken);
        counts.ShouldNotBeNull();
        counts.ShouldSatisfyAllConditions(
            () => counts.Counts["detected"].ShouldBe(2),
            () => counts.Counts["completed"].ShouldBe(0),
            () => counts.Counts["checks_pending"].ShouldBe(0),
            () => counts.Counts["rebase_pending"].ShouldBe(0),
            () => counts.Counts["merge_pending"].ShouldBe(0),
            () => counts.Counts["mark_ready_pending"].ShouldBe(0),
            () => counts.Counts["awaiting_input"].ShouldBe(0),
            () => counts.Counts.Count.ShouldBe(30));
    }
}
