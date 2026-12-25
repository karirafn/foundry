using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.Intake;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Domain.ValueObjects;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Modules.Improvement.Endpoints.SuggestionsTests;

/// <summary>The suggestion list, detail and dismiss endpoints through real wiring and the real database.</summary>
public sealed class WhenRequested : IAsyncDisposable
{
    private static readonly DateTimeOffset RaisedAt = new(2026, 11, 1, 9, 0, 0, TimeSpan.Zero);

    private readonly FoundryWebAppFactory _factory;
    private readonly HttpClient _client;

    public WhenRequested()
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
    public async Task WhenListed_ReturnsTheSuggestionsInRankingOrderWithTheirFields()
    {
        // Arrange
        MonitoredRepository repository = await SeedRepositoryAsync("owner/target");
        Guid roleRun = Guid.NewGuid();
        Guid low = await SeedSuggestionAsync("Low benefit", benefit: 3, target: repository.Id.Value, workerRunId: roleRun);
        Guid high = await SeedSuggestionAsync("High benefit", benefit: 5);

        // Act
        using JsonDocument page = await GetJsonAsync("/api/suggestions");

        // Assert
        JsonElement[] items = [.. page.RootElement.GetProperty("items").EnumerateArray()];
        items.Select(i => i.GetProperty("id").GetGuid()).ShouldBe([high, low]);
        JsonElement second = items[1];
        second.ShouldSatisfyAllConditions(
            () => second.GetProperty("title").GetString().ShouldBe("Low benefit"),
            () => second.GetProperty("state").GetString().ShouldBe("open"),
            () => second.GetProperty("stateReason").GetString().ShouldBe("upheld by vetting: The premise holds."),
            () => second.GetProperty("targetRepositoryId").GetGuid().ShouldBe(repository.Id.Value),
            () => second.GetProperty("targetName").GetString().ShouldBe("owner/target"),
            () => second.GetProperty("type").GetString().ShouldBe("feature"),
            () => second.GetProperty("benefit").GetInt32().ShouldBe(3),
            () => second.GetProperty("effort").GetString().ShouldBe("S"),
            () => second.GetProperty("confidence").GetString().ShouldBe("medium"),
            () => second.GetProperty("sightings").GetInt32().ShouldBe(1),
            () => second.GetProperty("reRaised").GetBoolean().ShouldBeFalse(),
            () => second.GetProperty("summary").GetString().ShouldBe("Runs guess the test command."),
            () => second.GetProperty("origin").GetProperty("role").GetString().ShouldBe("postmortem"),
            () => second.GetProperty("origin").GetProperty("at").GetDateTimeOffset().ShouldBe(RaisedAt),
            () => second.GetProperty("origin").GetProperty("workerRunId").GetGuid().ShouldBe(roleRun),
            () => second.GetProperty("origin").GetProperty("issueNumber").ValueKind.ShouldBe(JsonValueKind.Null),
            () => items[0].GetProperty("targetName").GetString().ShouldBe("Foundry"),
            () => page.RootElement.GetProperty("nextCursor").ValueKind.ShouldBe(JsonValueKind.Null));
    }

    [Fact]
    public async Task WhenAPageIsFull_TheCursorReturnsTheNextPageInOrder()
    {
        // Arrange
        Guid first = await SeedSuggestionAsync("First", benefit: 5);
        Guid second = await SeedSuggestionAsync("Second", benefit: 4);
        Guid third = await SeedSuggestionAsync("Third", benefit: 3);

        // Act
        using JsonDocument page1 = await GetJsonAsync("/api/suggestions?limit=2");
        string cursor = page1.RootElement.GetProperty("nextCursor").GetString().ShouldNotBeNull();
        using JsonDocument page2 = await GetJsonAsync($"/api/suggestions?limit=2&cursor={Uri.EscapeDataString(cursor)}");

        // Assert
        IdsOf(page1).ShouldBe([first, second]);
        IdsOf(page2).ShouldBe([third]);
        page2.RootElement.GetProperty("nextCursor").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task WhenTheLimitIsSmallerThanTheMatchingSet_TheTotalCountsEveryMatch()
    {
        // Arrange
        await SeedSuggestionAsync("First", benefit: 5);
        await SeedSuggestionAsync("Second", benefit: 4);
        await SeedSuggestionAsync("Third", benefit: 3);

        // Act
        using JsonDocument page = await GetJsonAsync("/api/suggestions?limit=1");

        // Assert
        page.RootElement.ShouldSatisfyAllConditions(
            root => root.GetProperty("items").GetArrayLength().ShouldBe(1),
            root => root.GetProperty("total").GetInt32().ShouldBe(3));
    }

    [Fact]
    public async Task WhenFilteredByState_TheTotalCountsOnlyThatState()
    {
        // Arrange
        Guid dismissed = await SeedSuggestionAsync("Dismissed");
        await SeedSuggestionAsync("Open one");
        await SeedSuggestionAsync("Open two");
        (await DismissAsync(dismissed, "Already covered by the linter")).StatusCode.ShouldBe(HttpStatusCode.OK);

        // Act
        using JsonDocument page = await GetJsonAsync("/api/suggestions?state=open&limit=1");

        // Assert
        page.RootElement.GetProperty("total").GetInt32().ShouldBe(2);
    }

    [Fact]
    public async Task WhenTheSecondPageIsRequested_TheTotalMatchesTheFirstPage()
    {
        // Arrange
        await SeedSuggestionAsync("First", benefit: 5);
        await SeedSuggestionAsync("Second", benefit: 4);
        await SeedSuggestionAsync("Third", benefit: 3);
        using JsonDocument page1 = await GetJsonAsync("/api/suggestions?limit=2");
        string cursor = page1.RootElement.GetProperty("nextCursor").GetString().ShouldNotBeNull();

        // Act
        using JsonDocument page2 = await GetJsonAsync($"/api/suggestions?limit=2&cursor={Uri.EscapeDataString(cursor)}");

        // Assert
        (page1.RootElement.GetProperty("total").GetInt32(), page2.RootElement.GetProperty("total").GetInt32())
            .ShouldBe((3, 3));
    }

    [Fact]
    public async Task WhenFilteredByTarget_ReturnsOnlyThatTarget()
    {
        // Arrange
        MonitoredRepository repository = await SeedRepositoryAsync("owner/target");
        Guid repositorySuggestion = await SeedSuggestionAsync("Repository", target: repository.Id.Value);
        Guid foundrySuggestion = await SeedSuggestionAsync("Foundry");

        // Act
        using JsonDocument byRepository = await GetJsonAsync($"/api/suggestions?target={repository.Id.Value}");
        using JsonDocument byFoundry = await GetJsonAsync("/api/suggestions?target=foundry");

        // Assert
        IdsOf(byRepository).ShouldBe([repositorySuggestion]);
        IdsOf(byFoundry).ShouldBe([foundrySuggestion]);
    }

    [Fact]
    public async Task WhenFilteredByStates_ReturnsOnlyThoseStatesWithTheReasonForEach()
    {
        // Arrange
        Guid dismissed = await SeedSuggestionAsync("Dismissed");
        await SeedSuggestionAsync("Open");
        (await DismissAsync(dismissed, "Already covered by the linter")).StatusCode.ShouldBe(HttpStatusCode.OK);

        // Act
        using JsonDocument page = await GetJsonAsync("/api/suggestions?state=dismissed&state=stale");

        // Assert
        JsonElement item = page.RootElement.GetProperty("items").EnumerateArray().ShouldHaveSingleItem();
        item.ShouldSatisfyAllConditions(
            () => item.GetProperty("id").GetGuid().ShouldBe(dismissed),
            () => item.GetProperty("state").GetString().ShouldBe("dismissed"),
            () => item.GetProperty("stateReason").GetString().ShouldBe("Already covered by the linter"));
    }

    [Theory]
    [InlineData("/api/suggestions?state=gone")]
    [InlineData("/api/suggestions?target=nowhere")]
    [InlineData("/api/suggestions?cursor=not-a-cursor")]
    [InlineData("/api/suggestions?limit=0")]
    [InlineData("/api/suggestions?limit=101")]
    public async Task WhenAFilterIsInvalid_ReturnsBadRequest(string url)
    {
        // Act
        HttpResponseMessage response = await _client.GetAsync(new Uri(url, UriKind.Relative), Ct);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task WhenTheDetailIsRequested_ReturnsTheReasonsTheCitedSnapshotsAndTheSightings()
    {
        // Arrange
        Guid roleRun = Guid.NewGuid();
        Guid suggestionId = await SeedSuggestionAsync("Detailed", workerRunId: roleRun);

        // Act
        using JsonDocument detail = await GetJsonAsync($"/api/suggestions/{suggestionId}");

        // Assert
        JsonElement root = detail.RootElement;
        JsonElement metric = root.GetProperty("citedMetrics").EnumerateArray().ShouldHaveSingleItem();
        JsonElement sighting = root.GetProperty("sightingHistory").EnumerateArray().ShouldHaveSingleItem();
        root.ShouldSatisfyAllConditions(
            () => root.GetProperty("title").GetString().ShouldBe("Detailed"),
            () => root.GetProperty("summary").GetString().ShouldBe("Runs guess the test command."),
            () => root.GetProperty("change").GetString().ShouldBe("Add a test command field."),
            () => root.GetProperty("acceptanceCriteria").EnumerateArray().ShouldHaveSingleItem().GetString()
                .ShouldBe("The template has a test command field."),
            () => metric.GetProperty("label").GetString().ShouldBe("e1"),
            () => metric.GetProperty("definition").GetString().ShouldBe("runs that guessed the test command"),
            () => metric.GetProperty("value").GetDecimal().ShouldBe(3m),
            () => metric.GetProperty("denominator").GetDecimal().ShouldBe(10m),
            () => sighting.GetProperty("role").GetString().ShouldBe("postmortem"),
            () => sighting.GetProperty("workerRunId").GetGuid().ShouldBe(roleRun),
            () => sighting.GetProperty("counted").GetBoolean().ShouldBeTrue(),
            () => root.GetProperty("measurement").ValueKind.ShouldBe(JsonValueKind.Null));
    }

    [Fact]
    public async Task WhenTheSuggestionIsUnknown_DetailAndDismissReturnNotFound()
    {
        // Act
        HttpResponseMessage detail = await _client.GetAsync(new Uri($"/api/suggestions/{Guid.NewGuid()}", UriKind.Relative), Ct);
        HttpResponseMessage dismiss = await DismissAsync(Guid.NewGuid(), "Not needed");

        // Assert
        (detail.StatusCode, dismiss.StatusCode).ShouldBe((HttpStatusCode.NotFound, HttpStatusCode.NotFound));
    }

    [Fact]
    public async Task WhenAnOpenSuggestionIsDismissed_ReturnsItDismissedWithTheReason()
    {
        // Arrange
        Guid suggestionId = await SeedSuggestionAsync("To dismiss");

        // Act
        HttpResponseMessage response = await DismissAsync(suggestionId, "  Not worth the effort  ");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        body.RootElement.ShouldSatisfyAllConditions(
            root => root.GetProperty("state").GetString().ShouldBe("dismissed"),
            root => root.GetProperty("stateReason").GetString().ShouldBe("Not worth the effort"));
    }

    [Fact]
    public async Task WhenTheSuggestionIsNotOpen_DismissReturnsConflict()
    {
        // Arrange
        Guid suggestionId = await SeedSuggestionAsync("Already dismissed");
        (await DismissAsync(suggestionId, "First")).StatusCode.ShouldBe(HttpStatusCode.OK);

        // Act
        HttpResponseMessage response = await DismissAsync(suggestionId, "Second");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(301)]
    public async Task WhenTheReasonIsBlankOrTooLong_DismissReturnsBadRequestAndKeepsItOpen(int length)
    {
        // Arrange
        Guid suggestionId = await SeedSuggestionAsync("Kept open");

        // Act
        HttpResponseMessage response = await DismissAsync(suggestionId, new string('r', length));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        using JsonDocument detail = await GetJsonAsync($"/api/suggestions/{suggestionId}");
        detail.RootElement.GetProperty("state").GetString().ShouldBe("open");
    }

    private static Guid[] IdsOf(JsonDocument page) =>
        [.. page.RootElement.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid())];

    private async Task<JsonDocument> GetJsonAsync(string url)
    {
        HttpResponseMessage response = await _client.GetAsync(new Uri(url, UriKind.Relative), Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
    }

    private Task<HttpResponseMessage> DismissAsync(Guid suggestionId, string reason) =>
        _client.PostAsJsonAsync(new Uri($"/api/suggestions/{suggestionId}/dismiss", UriKind.Relative), new { reason }, Ct);

    private async Task<MonitoredRepository> SeedRepositoryAsync(string slug)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
        MonitoredRepository repository = MonitoredRepository.Create(
            RepositorySlug.Create(slug).ValueOrThrow(), "github.com", pollInterval: null, position: 0).ValueOrThrow();
        repository.SetEligibility(new RepositoryEligibility.Eligible());
        dbContext.Set<MonitoredRepository>().Add(repository);
        await dbContext.SaveChangesAsync(Ct);
        return repository;
    }

    /// <summary>
    /// Raises one suggestion through intake, citing one entry of the target repository when there is one, and opens it
    /// with a <c>holds</c> verdict.
    /// </summary>
    private async Task<Guid> SeedSuggestionAsync(string title, int benefit = 4, Guid? target = null, Guid? workerRunId = null)
    {
        MonitoredRepositoryId? repositoryId = target is { } id ? MonitoredRepositoryId.From(id) : null;
        MetricEntry entry = MetricEntry.Create(
                MetricEntryId.Create("e1").ValueOrThrow(),
                "runs that guessed the test command",
                3m,
                10m,
                [Guid.NewGuid()],
                repositoryId)
            .ValueOrThrow();
        SuggestionProposal proposal = new(
            repositoryId,
            title,
            "Runs guess the test command.",
            "Add a test command field.",
            ["The template has a test command field."],
            "feature",
            benefit,
            "S",
            "medium",
            ["e1"]);

        IntakeResult result = SuggestionIntake.TakeIn(
            new ImprovementVerdict([proposal], [], []),
            new IntakeContext(
                ImprovementRole.Postmortem,
                workerRunId ?? Guid.NewGuid(),
                [entry],
                new HashSet<SuggestionId>(),
                [],
                new Dictionary<Guid, DateTimeOffset>(),
                RaisedAt));
        Suggestion suggestion = result.Raised.ShouldHaveSingleItem();
        SuggestionVetting.Uphold(suggestion, RaisedAt);

        using IServiceScope scope = _factory.Services.CreateScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
        dbContext.Set<Suggestion>().Add(suggestion);
        await dbContext.SaveChangesAsync(Ct);
        return suggestion.Id.Value;
    }
}
