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

namespace Foundry.IntegrationTests.Modules.Issues.Endpoints.GetIssuesTests;

public sealed class WhenResolvedFilteredByMerged : IAsyncDisposable
{
    private readonly FoundryWebAppFactory _factory;
    private readonly HttpClient _client;

    private static readonly DateTimeOffset BaseTime = new(2026, 6, 26, 12, 0, 0, TimeSpan.Zero);

    public WhenResolvedFilteredByMerged()
    {
        _factory = new FoundryWebAppFactory();
        _client = _factory.CreateClient();
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    private async Task SeedAsync(int issueNumber, string title, bool merged = false, int hoursAgo = 0)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();

        DateTimeOffset detectedAt = BaseTime.AddHours(-hoursAgo);
        IssueBuilder builder = new IssueBuilder()
            .WithMonitoredRepositoryId(MonitoredRepositoryId.New())
            .WithIssueNumber(issueNumber)
            .WithTitle(title)
            .WithLabels([])
            .WithDetectedAt(detectedAt)
            .WithBranchName($"feat/{issueNumber}-fix")
            .WithPullRequestUrl($"https://github.com/owner/repo/pull/{issueNumber}")
            .WithFeedbackCutoffAt(detectedAt.AddHours(1))
            .WithCompletedAt(detectedAt.AddHours(2));

        dbContext.Set<Issue>().Add(merged ? builder.Merged() : builder.Completed());
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private async Task<HttpResponseMessage> GetAsync(string query) =>
        await _client.GetAsync(new Uri("/api/issues?" + query, UriKind.Relative), TestContext.Current.CancellationToken);

    private static async Task<int[]> NumbersAsync(HttpResponseMessage response)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        PagedIssues? page = await response.Content.ReadFromJsonAsync<PagedIssues>(TestContext.Current.CancellationToken);
        page.ShouldNotBeNull();
        return [.. page.Items.Select(i => i.IssueNumber).Order()];
    }

    [Theory]
    [InlineData("true", new[] { 2 })]
    [InlineData("false", new[] { 1 })]
    public async Task ReturnsOnlyIssuesWithMatchingPullRequestOutcome(string merged, int[] expected)
    {
        await SeedAsync(1, "Closed one", merged: false);
        await SeedAsync(2, "Merged one", merged: true);

        (await NumbersAsync(await GetAsync($"states=completed&merged={merged}"))).ShouldBe(expected);
    }
}
