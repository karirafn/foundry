using System.Net;
using System.Net.Http.Json;

using Foundry.Modules.Improvement.Domain.Postmortems;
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

namespace Foundry.IntegrationTests.Modules.Issues.Endpoints.GetIssuesTests;

public sealed class WhenNoStatesRequested : IAsyncDisposable
{
    private readonly FoundryWebAppFactory _factory;
    private readonly HttpClient _client;

    private static readonly MonitoredRepositoryId RepositoryId = MonitoredRepositoryId.New();

    public WhenNoStatesRequested()
    {
        _factory = new FoundryWebAppFactory();
        _client = _factory.CreateClient();
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    private async Task SeedActiveIssueAsync(int issueNumber)
    {
        // No POST endpoint for issues — seed directly via DbContext.
        using IServiceScope scope = _factory.Services.CreateScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();

        DetectedIssue issue = new IssueBuilder()
            .WithMonitoredRepositoryId(RepositoryId)
            .WithIssueNumber(issueNumber)
            .WithTitle($"Active Issue {issueNumber}")
            .WithLabels([])
            .Detected();

        dbContext.Set<Issue>().Add(issue);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    // Finished an hour ago, so with no postmortem record it is past the decision window and off the board.
    private async Task<CompletedIssue> SeedResolvedIssueAsync(int issueNumber)
    {
        // No POST endpoint for issues — seed directly via DbContext.
        using IServiceScope scope = _factory.Services.CreateScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();

        CompletedIssue completed = new IssueBuilder()
            .WithMonitoredRepositoryId(RepositoryId)
            .WithIssueNumber(issueNumber)
            .WithTitle($"Resolved Issue {issueNumber}")
            .WithLabels([])
            .WithDetectedAt(DateTimeOffset.UtcNow.AddHours(-2))
            .WithBranchName("feat/1-fix")
            .WithPullRequestUrl("https://github.com/owner/repo/pull/10")
            .WithFeedbackCutoffAt(DateTimeOffset.UtcNow.AddHours(-1))
            .WithCompletedAt(DateTimeOffset.UtcNow.AddHours(-1))
            .Completed();

        dbContext.Set<Issue>().Add(completed);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        return completed;
    }

    private async Task SeedPostmortemAsync(Postmortem postmortem)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();

        dbContext.Set<Postmortem>().Add(postmortem);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ReturnsACompletedIssueWhosePostmortemIsRequested()
    {
        // Arrange
        await SeedActiveIssueAsync(issueNumber: 1);
        CompletedIssue completed = await SeedResolvedIssueAsync(issueNumber: 2);
        await SeedPostmortemAsync(
            Postmortem.Request(PostmortemId.New(), completed.Id.Value, Guid.NewGuid(), completed.EnteredStateAt));

        // Act
        HttpResponseMessage response = await _client.GetAsync(
            new Uri("/api/issues", UriKind.Relative),
            TestContext.Current.CancellationToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        PagedIssues? result = await response.Content
            .ReadFromJsonAsync<PagedIssues>(TestContext.Current.CancellationToken);
        result.ShouldNotBeNull().Items
            .Select(i => (i.IssueNumber, i.State, i.AwaitsPostmortem))
            .ShouldBe([(1, "detected", false), (2, "completed", true)], ignoreOrder: true);
    }

    [Fact]
    public async Task ExcludesACompletedIssueWhosePostmortemWasSkipped()
    {
        // Arrange
        await SeedActiveIssueAsync(issueNumber: 1);
        CompletedIssue completed = await SeedResolvedIssueAsync(issueNumber: 2);
        await SeedPostmortemAsync(Postmortem.Skip(
            PostmortemId.New(),
            completed.Id.Value,
            Guid.NewGuid(),
            completed.EnteredStateAt,
            PostmortemSkippedReason.NoFriction));

        // Act
        HttpResponseMessage response = await _client.GetAsync(
            new Uri("/api/issues", UriKind.Relative),
            TestContext.Current.CancellationToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        PagedIssues? result = await response.Content
            .ReadFromJsonAsync<PagedIssues>(TestContext.Current.CancellationToken);
        result.ShouldNotBeNull().Items.ShouldHaveSingleItem().IssueNumber.ShouldBe(1);
    }

    [Fact]
    public async Task ReturnsActiveIssuesAndExcludesResolved()
    {
        // Arrange
        await SeedActiveIssueAsync(issueNumber: 1);
        await SeedResolvedIssueAsync(issueNumber: 2);

        // Act
        HttpResponseMessage response = await _client.GetAsync(
            new Uri("/api/issues", UriKind.Relative),
            TestContext.Current.CancellationToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        PagedIssues? result = await response.Content
            .ReadFromJsonAsync<PagedIssues>(TestContext.Current.CancellationToken);
        result.ShouldNotBeNull();
        IssueSummary summary = result.Items.ShouldHaveSingleItem();
        summary.ShouldSatisfyAllConditions(
            () => summary.IssueNumber.ShouldBe(1),
            () => summary.State.ShouldBe("detected"));
        result.NextCursor.ShouldBeNull();
    }

    [Fact]
    public async Task ReturnsSinglePageWithNullCursor()
    {
        // Arrange
        await SeedActiveIssueAsync(issueNumber: 1);

        // Act
        HttpResponseMessage response = await _client.GetAsync(
            new Uri("/api/issues", UriKind.Relative),
            TestContext.Current.CancellationToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        PagedIssues? result = await response.Content
            .ReadFromJsonAsync<PagedIssues>(TestContext.Current.CancellationToken);
        result.ShouldNotBeNull();
        result.Items.ShouldHaveSingleItem();
        result.NextCursor.ShouldBeNull();
    }
}
