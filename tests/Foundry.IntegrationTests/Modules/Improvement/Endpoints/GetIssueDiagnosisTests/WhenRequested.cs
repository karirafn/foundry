using System.Net;
using System.Text.Json;

using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;

using Microsoft.Extensions.DependencyInjection;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Modules.Improvement.Endpoints.GetIssueDiagnosisTests;

public sealed class WhenRequested : IAsyncDisposable
{
    private readonly FoundryWebAppFactory _factory;
    private readonly HttpClient _client;

    public WhenRequested()
    {
        _factory = new FoundryWebAppFactory();
        _client = _factory.CreateClient();
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task WhenTheIssueHasNoDiagnosis_ReturnsNotFound()
    {
        // Act
        HttpResponseMessage response = await _client.GetAsync(
            new Uri($"/api/issues/{Guid.NewGuid()}/diagnosis", UriKind.Relative),
            TestContext.Current.CancellationToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task WhenAPostmortemDiagnosedTheIssue_ReturnsItsDiagnosisWithTheCitedEvidence()
    {
        // Arrange
        Guid issueId = Guid.NewGuid();
        Guid runBehindFact = Guid.NewGuid();
        WorkerRunId postmortemRunId = WorkerRunId.New();
        await CompletePostmortemAsync(new PostmortemRunCompleted(
            issueId,
            postmortemRunId,
            Guid.NewGuid(),
            new PostmortemDiagnosis(
                "flaky_checks",
                "The build check failed twice on an unrelated network timeout.",
                ["i2"],
                [new PostmortemFriction("environment", "slow network")]),
            Suggestion: null,
            Sighting: null,
            [
                new PostmortemFact("i1", "Issue entered completed", null, []),
                new PostmortemFact("i2", "Run failed: checks failed", 2m, [runBehindFact]),
            ],
            Suggestions: [],
            new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero)));

        // Act
        HttpResponseMessage response = await _client.GetAsync(
            new Uri($"/api/issues/{issueId}/diagnosis", UriKind.Relative),
            TestContext.Current.CancellationToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        JsonElement root = body.RootElement;
        JsonElement evidence = root.GetProperty("evidence").EnumerateArray().ShouldHaveSingleItem();
        root.ShouldSatisfyAllConditions(
            () => root.GetProperty("workerRunId").GetGuid().ShouldBe(postmortemRunId.Value),
            () => root.GetProperty("category").GetString().ShouldBe("flaky_checks"),
            () => root.GetProperty("summary").GetString().ShouldBe("The build check failed twice on an unrelated network timeout."),
            () => root.GetProperty("friction").EnumerateArray().Select(item => item.GetString()).ShouldBe(["environment: slow network"]),
            () => evidence.GetProperty("entryId").GetString().ShouldBe("i2"),
            () => evidence.GetProperty("value").GetDecimal().ShouldBe(2m),
            () => evidence.GetProperty("runIds").EnumerateArray().Select(id => id.GetGuid()).ShouldBe([runBehindFact]));
    }

    private async Task CompletePostmortemAsync(PostmortemRunCompleted @event)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        IIntegrationEventHandler<PostmortemRunCompleted> handler = scope.ServiceProvider
            .GetServices<IIntegrationEventHandler<PostmortemRunCompleted>>()
            .ShouldHaveSingleItem();
        await handler.HandleAsync(@event, TestContext.Current.CancellationToken);
    }
}
