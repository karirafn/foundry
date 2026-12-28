using System.Net;
using System.Net.Http.Json;

using Foundry.IntegrationTests.Modules.Monitoring;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Modules.Issues.Endpoints.GetIssueByIdTests;

public sealed class WhenIssueIsCompleted : IAsyncDisposable
{
    private const string PullRequestUrl = "https://github.com/owner/repo/pull/21";

    private readonly FoundryWebAppFactory _factory;
    private readonly HttpClient _client;

    public WhenIssueIsCompleted()
    {
        _factory = new FoundryWebAppFactory();
        _client = _factory.CreateClient();
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    private async Task<CompletedIssue> SeedMergedIssueAsync()
    {
        Guid accountId = await AccountSeeder.SeedGitHubAccountAsync(_factory);
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.From(
            await RepositorySeeder.SeedRepositoryAsync(_factory, accountId));
        await AccountSeeder.SetOwnerNamespacesAsync(_factory, accountId, "owner");

        // No POST endpoint exists for issues — seed directly through DbContext.
        using IServiceScope scope = _factory.Services.CreateScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();

        CompletedIssue issue = new IssueBuilder()
            .WithMonitoredRepositoryId(repositoryId)
            .WithIssueNumber(21)
            .WithTitle("A completed issue")
            .WithUrl(ProviderUrl.Create("https://github.com/owner/repo/issues/21").ValueOrThrow())
            .WithLabels([])
            .WithBranchName("feat/21-done")
            .WithPullRequestUrl(PullRequestUrl)
            .WithFeedbackCutoffAt(DateTimeOffset.UtcNow.AddHours(-2))
            .WithCompletedAt(DateTimeOffset.UtcNow.AddHours(-1))
            .Merged();
        dbContext.Set<Issue>().Add(issue);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        return issue;
    }

    private async Task<IssueSummary> GetSummaryAsync(IssueId issueId)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        IIssueQueries queries = scope.ServiceProvider.GetRequiredService<IIssueQueries>();
        IssueSummary? summary = await queries.GetIssueSummaryAsync(issueId, TestContext.Current.CancellationToken);
        return summary.ShouldNotBeNull();
    }

    [Fact]
    public async Task WhenIssueIsMerged_DetailCarriesItsSummary()
    {
        // Arrange
        CompletedIssue issue = await SeedMergedIssueAsync();
        IssueSummary expected = await GetSummaryAsync(issue.Id);

        // Act
        HttpResponseMessage response = await _client.GetAsync(
            new Uri($"/api/issues/{issue.Id.Value}", UriKind.Relative),
            TestContext.Current.CancellationToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        IssueDetail? detail = await response.Content.ReadFromJsonAsync<IssueDetail>(
            TestContext.Current.CancellationToken);
        IssueSummary summary = detail.ShouldNotBeNull().Summary.ShouldNotBeNull();
        summary.ShouldSatisfyAllConditions(
            () => (summary with { Lifecycle = null, BlockedBy = null })
                .ShouldBe(expected with { Lifecycle = null, BlockedBy = null }),
            () => summary.Lifecycle.ShouldBe(expected.Lifecycle),
            () => summary.BlockedBy.ShouldBe(expected.BlockedBy),
            () => summary.State.ShouldBe("completed"),
            () => summary.PullRequestUrl.ShouldBe(PullRequestUrl),
            () => summary.PullRequestMerged.ShouldBe(true),
            () => summary.ProviderType.ShouldBe("github"),
            () => summary.Lifecycle.ShouldNotBeNull().ShouldNotBeEmpty());
    }
}
