using System.Net;
using System.Net.Http.Json;

using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Shared;
using Foundry.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Modules.Issues.Endpoints.FixChecksTests;

public sealed class WhenReviewChecksStillFail : IAsyncDisposable
{
    private const string VerifiedHead = "0123456789abcdef0123456789abcdef01234567";

    private static readonly FailingCheck ScriptFailure = new("build", "failure", "https://ci.example/build");

    private static readonly FailingCheck InfrastructureFailure =
        new("deploy", "ci_quota_exceeded", "https://ci.example/deploy", IsInfrastructureFailure: true);

    private readonly FoundryWebAppFactory _factory;
    private readonly HttpClient _client;

    public WhenReviewChecksStillFail()
    {
        _factory = new FoundryWebAppFactory();
        _client = _factory.CreateClient();
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    private async Task<ReviewIssue> SeedReviewAsync(ChecksOutcome checksOutcome)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();

        ReviewIssue review = new IssueBuilder()
            .WithMonitoredRepositoryId(MonitoredRepositoryId.New())
            .WithIssueNumber(1)
            .WithChecksOutcome(checksOutcome)
            .WithVerifiedHeadSha(VerifiedHead)
            .Review();

        dbContext.Set<Issue>().Add(review);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        return review;
    }

    private Task<HttpResponseMessage> PostFixChecksAsync(IssueId id) =>
        _client.PostAsync(
            new Uri($"/api/issues/{id.Value}/fix-checks", UriKind.Relative),
            content: null,
            TestContext.Current.CancellationToken);

    [Fact]
    public async Task PersistsARevisionQueuedForTheFixableChecksOnTheVerifiedHead()
    {
        // Arrange
        ReviewIssue review = await SeedReviewAsync(new ChecksOutcome.StillFailing([ScriptFailure, InfrastructureFailure]));

        // Act
        HttpResponseMessage response = await PostFixChecksAsync(review.Id);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        IssueDetail? detail = await response.Content.ReadFromJsonAsync<IssueDetail>(TestContext.Current.CancellationToken);
        detail.ShouldNotBeNull().State.ShouldBe("revision_queued");

        using IServiceScope scope = _factory.Services.CreateScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
        Issue? persisted = await dbContext.Set<Issue>()
            .FirstOrDefaultAsync(i => i.Id == review.Id, TestContext.Current.CancellationToken);
        RevisionQueuedIssue queued = persisted.ShouldBeOfType<RevisionQueuedIssue>();
        queued.ShouldSatisfyAllConditions(
            () => queued.ChecksFixAttempts.ShouldBe(1),
            () => queued.Trigger.ShouldBeOfType<RevisionTrigger.FailedChecks>().ShouldSatisfyAllConditions(
                t => t.FailingChecks.ShouldHaveSingleItem().Name.ShouldBe(ScriptFailure.Name),
                t => t.HeadSha.ShouldBe(VerifiedHead)));
    }

    [Fact]
    public async Task ReturnsConflictWhenTheChecksPassed()
    {
        // Arrange
        ReviewIssue review = await SeedReviewAsync(new ChecksOutcome.Passed());

        // Act
        HttpResponseMessage response = await PostFixChecksAsync(review.Id);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task ReturnsNotFoundForAnUnknownIssue()
    {
        // Act
        HttpResponseMessage response = await PostFixChecksAsync(IssueId.New());

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }
}
