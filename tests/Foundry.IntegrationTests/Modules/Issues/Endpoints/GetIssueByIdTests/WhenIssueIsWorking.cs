using System.Net;
using System.Net.Http.Json;

using Foundry.IntegrationTests.Modules.Monitoring;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Modules.Issues.Endpoints.GetIssueByIdTests;

public sealed class WhenIssueIsWorking : IAsyncDisposable
{
    private readonly FoundryWebAppFactory _factory;
    private readonly HttpClient _client;

    public WhenIssueIsWorking()
    {
        _factory = new FoundryWebAppFactory();
        _client = _factory.CreateClient();
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    private async Task<InProgressIssue> SeedInProgressIssueWithFinishedRunAsync()
    {
        Guid accountId = await AccountSeeder.SeedGitHubAccountAsync(_factory);
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.From(
            await RepositorySeeder.SeedRepositoryAsync(_factory, accountId));
        await AccountSeeder.SetOwnerNamespacesAsync(_factory, accountId, "owner");

        // No POST endpoint exists for issues or worker runs — seed directly through DbContext.
        using IServiceScope scope = _factory.Services.CreateScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();

        InProgressIssue issue = new IssueBuilder()
            .WithMonitoredRepositoryId(repositoryId)
            .WithIssueNumber(12)
            .WithTitle("A working issue")
            .WithUrl(ProviderUrl.Create("https://github.com/owner/repo/issues/12").ValueOrThrow())
            .WithLabels([])
            .InProgress();
        dbContext.Set<Issue>().Add(issue);

        ActiveRun active = StartingRun.Begin(issue.Id, WorkerRunId.New()).Activate(
            ContainerId.From("container-summary-test"),
            BranchName.From("feat/12-working"),
            repositoryId);
        RunResultSummary result = RunResultSummary.Create(
            resultText: null,
            subtype: null,
            isError: false,
            durationMs: 1500,
            numTurns: 4,
            totalCostUsd: 0.12m,
            tokens: new TokenUsage(100, 0, 0, 50));
        dbContext.Set<WorkerRun>().Add(
            active.Complete(exitCode: 0, branchName: null, pullRequestUrl: null, resultSummary: result));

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
    public async Task WhenIssueIsInProgress_DetailCarriesItsSummary()
    {
        // Arrange
        InProgressIssue issue = await SeedInProgressIssueWithFinishedRunAsync();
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
            () => summary.Id.ShouldBe(issue.Id.Value),
            () => summary.State.ShouldBe("in_progress"),
            () => summary.ProviderType.ShouldBe("github"),
            () => summary.RunStats.ShouldNotBeNull().RunCount.ShouldBe(1),
            () => summary.Lifecycle.ShouldNotBeNull().ShouldContain(step =>
                step.Step == LifecycleStepInfo.ImplementStep && step.Status == LifecycleStepInfo.CurrentStatus));
    }
}
