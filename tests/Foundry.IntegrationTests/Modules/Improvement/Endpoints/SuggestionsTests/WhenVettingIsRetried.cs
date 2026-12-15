using System.Net;
using System.Text.Json;

using Foundry.Modules.Improvement.Contracts.Events;
using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.Intake;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Shared.Infrastructure.Outbox;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Modules.Improvement.Endpoints.SuggestionsTests;

/// <summary>A suggestion whose vetting attempts are spent, listed and retried through real wiring and the real database.</summary>
public sealed class WhenVettingIsRetried : IAsyncDisposable
{
    private static readonly DateTimeOffset RaisedAt = new(2026, 11, 1, 9, 0, 0, TimeSpan.Zero);

    private readonly FoundryWebAppFactory _factory;
    private readonly HttpClient _client;

    public WhenVettingIsRetried()
    {
        _factory = new FoundryWebAppFactory();
        _client = _factory.CreateClient();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task WhenTheBudgetIsSpent_TheListReportsTheVettingFailure()
    {
        // Arrange
        Guid id = await SeedAsync(spendBudget: true);

        // Act
        using JsonDocument page = await GetJsonAsync("/api/suggestions?state=vetting");

        // Assert
        JsonElement item = page.RootElement.GetProperty("items").EnumerateArray().ShouldHaveSingleItem();
        item.ShouldSatisfyAllConditions(
            () => item.GetProperty("id").GetGuid().ShouldBe(id),
            () => item.GetProperty("state").GetString().ShouldBe("vetting"),
            () => item.GetProperty("vettingFailure").GetString().ShouldBe("timeout: the run timed out"));
    }

    [Fact]
    public async Task WhenRetried_ClearsTheFailureAndQueuesAVettingRequest()
    {
        // Arrange
        Guid id = await SeedAsync(spendBudget: true);

        // Act
        HttpResponseMessage response = await RetryAsync(id);

        // Assert
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Suggestion stored = await ReadAsync(id);
        List<OutboxMessage> requests = await RequestsAsync();
        response.ShouldSatisfyAllConditions(
            () => response.StatusCode.ShouldBe(HttpStatusCode.OK),
            () => body.RootElement.GetProperty("vettingFailure").ValueKind.ShouldBe(JsonValueKind.Null),
            () => stored.VettingAttempts.ShouldBe(0),
            () => requests.ShouldHaveSingleItem().Payload.ShouldContain(stored.CurrentVettingId!.Value.ToString()));
    }

    [Fact]
    public async Task WhenTheSuggestionIsOpen_TheRetryIsRefusedWith409()
    {
        // Arrange
        Guid id = await SeedAsync(spendBudget: false, enterVetting: false);

        // Act
        HttpResponseMessage response = await RetryAsync(id);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task WhenTheSuggestionIsUnknown_TheRetryReturns404()
    {
        // Act
        HttpResponseMessage response = await RetryAsync(Guid.NewGuid());

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    private Task<HttpResponseMessage> RetryAsync(Guid id) =>
        _client.PostAsync(new Uri($"/api/suggestions/{id}/vetting/retry", UriKind.Relative), content: null, Ct);

    private async Task<JsonDocument> GetJsonAsync(string url)
    {
        HttpResponseMessage response = await _client.GetAsync(new Uri(url, UriKind.Relative), Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
    }

    private async Task<Suggestion> ReadAsync(Guid id)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
        SuggestionId suggestionId = SuggestionId.From(id);
        return await dbContext.Set<Suggestion>().AsNoTracking().SingleAsync(s => s.Id == suggestionId, Ct);
    }

    private async Task<List<OutboxMessage>> RequestsAsync()
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
        List<OutboxMessage> messages = await dbContext.Set<OutboxMessage>().AsNoTracking().ToListAsync(Ct);
        return [.. messages.Where(m => m.Type.Contains(nameof(SuggestionVettingRequested), StringComparison.Ordinal))];
    }

    private async Task<Guid> SeedAsync(bool spendBudget, bool enterVetting = true)
    {
        MetricEntry entry = MetricEntry.Create(
                MetricEntryId.Create("e1").ValueOrThrow(),
                "runs that guessed the test command",
                3m,
                10m,
                [Guid.NewGuid()],
                null)
            .ValueOrThrow();
        SuggestionProposal proposal = new(
            null,
            "Name the test command",
            "Runs guess the test command.",
            "Add a test command field.",
            ["The template has a test command field."],
            "feature",
            4,
            "S",
            "medium",
            ["e1"]);
        Suggestion suggestion = SuggestionIntake.TakeIn(
                new ImprovementVerdict([proposal], [], []),
                new IntakeContext(
                    ImprovementRole.Postmortem,
                    Guid.NewGuid(),
                    [entry],
                    new HashSet<SuggestionId>(),
                    [],
                    new Dictionary<Guid, DateTimeOffset>(),
                    RaisedAt))
            .Raised.ShouldHaveSingleItem();

        if (enterVetting)
        {
            suggestion.EnterVetting(RaisedAt.AddHours(1), "routed through vetting", workerRunId: null).ShouldBeTrue();
        }

        for (int attempt = 0; spendBudget && attempt < Suggestion.VettingAttemptBudget; attempt++)
        {
            suggestion.RecordVettingFailed(suggestion.CurrentVettingId!.Value, "timeout", "the run timed out", isHold: false).ShouldBeTrue();
        }

        suggestion.ClearIntegrationEvents();

        using IServiceScope scope = _factory.Services.CreateScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
        dbContext.Set<Suggestion>().Add(suggestion);
        await dbContext.SaveChangesAsync(Ct);
        return suggestion.Id.Value;
    }
}
