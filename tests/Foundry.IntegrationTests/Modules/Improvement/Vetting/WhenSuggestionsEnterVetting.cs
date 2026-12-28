using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using Foundry.Modules.Improvement.Contracts.Events;
using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.Intake;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Improvement.Features.Intake;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Settings.Domain.Entities;
using Foundry.Shared;
using Foundry.Shared.Infrastructure.Outbox;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Modules.Improvement.Vetting;

/// <summary>
/// New and re-raised suggestions enter vetting through real wiring and the real database: verdict intake raises them into
/// vetting with a vetting request in the outbox, a <c>holds</c> verdict opens them, and only an open one counts for the
/// operator or may be filed.
/// </summary>
public sealed class WhenSuggestionsEnterVetting : IAsyncDisposable
{
    private readonly FoundryWebAppFactory _factory;
    private readonly HttpClient _client;

    public WhenSuggestionsEnterVetting()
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
    public async Task WhenIntakeRaisesASuggestion_ItIsStoredInVettingWithItsRequestInTheOutbox()
    {
        // Act
        Guid id = await RaiseAsync("Name the test command");

        // Assert
        Suggestion stored = await ReadAsync(id);
        List<SuggestionVettingRequested> requests = await RequestsAsync();
        SuggestionVettingRequested request = requests.ShouldHaveSingleItem();
        request.ShouldSatisfyAllConditions(
            () => stored.State.ShouldBe(SuggestionState.Vetting),
            () => request.SuggestionId.ShouldBe(id),
            () => request.VettingId.ShouldBe(stored.CurrentVettingId!.Value),
            () => request.Round.ShouldBe(0));
    }

    [Fact]
    public async Task WhenTheVettingVerdictHolds_TheRaisedSuggestionOpens()
    {
        // Arrange
        Guid id = await RaiseAsync("Name the test command");
        SuggestionVettingRequested request = (await RequestsAsync()).ShouldHaveSingleItem();
        Guid vettingRun = Guid.NewGuid();

        // Act
        await HandleAsync(new SuggestionVettingCompleted(
            id,
            request.VettingId,
            vettingRun,
            SuggestionVettingVerdicts.Holds,
            "The premise holds.",
            Reworked: null,
            DateTimeOffset.UtcNow));

        // Assert
        Suggestion stored = await ReadAsync(id);
        SuggestionStateChange change = stored.StateHistory.OrderBy(c => c.ChangedAt).Last();
        stored.ShouldSatisfyAllConditions(
            () => stored.State.ShouldBe(SuggestionState.Open),
            () => change.From.ShouldBe(SuggestionState.Vetting),
            () => change.WorkerRunId.ShouldBe(vettingRun));
    }

    [Fact]
    public async Task WhenADismissedSuggestionIsReRaised_ItReturnsToVettingWithANewRequestInTheOutbox()
    {
        // Arrange
        Guid id = await RaiseAsync("Name the test command");
        await ChangeAsync(id, s => s.Dismiss(SuggestionText.Create("Not now").ValueOrThrow(), DateTimeOffset.UtcNow.AddDays(-2)).ShouldBeTrue());
        Guid laterRun = Guid.NewGuid();

        // Act
        await ChangeAsync(id, s => s.Cite(
                ImprovementRole.Retrospective,
                Guid.NewGuid(),
                [new EvidenceSnapshot("e1", "runs that guessed the test command", 5m, 10m, [laterRun], RepositoryId: null, RepositoryScoped: false)],
                "The failures came back.",
                new Dictionary<Guid, DateTimeOffset> { [laterRun] = DateTimeOffset.UtcNow.AddDays(-1) },
                DateTimeOffset.UtcNow)
            .ShouldBe(CitationOutcome.Reopened));

        // Assert
        Suggestion stored = await ReadAsync(id);
        List<SuggestionVettingRequested> requests = await RequestsAsync();
        stored.ShouldSatisfyAllConditions(
            () => stored.State.ShouldBe(SuggestionState.Vetting),
            () => stored.ReRaised.ShouldBeTrue(),
            () => requests.Count.ShouldBe(2),
            () => requests.Select(r => r.VettingId).ShouldContain(stored.CurrentVettingId!.Value));
    }

    [Fact]
    public async Task WhenAPersonCreatesAnIssueFromASuggestionInVetting_TheRequestIsRefused()
    {
        // Arrange
        await SetEligibleFoundryRepositoryAsync();
        Guid id = await RaiseAsync("Name the test command");

        // Act
        HttpResponseMessage response = await _client.PostAsJsonAsync(
            new Uri($"/api/suggestions/{id}/issue", UriKind.Relative),
            new { title = "Name the test command", body = "Body" },
            Ct);

        // Assert
        using JsonDocument problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        response.ShouldSatisfyAllConditions(
            () => response.StatusCode.ShouldBe(HttpStatusCode.Conflict),
            () => problem.RootElement.GetProperty("detail").GetString()
                .ShouldBe("Only an open suggestion can become an issue; this one is vetting."));
    }

    [Fact]
    public async Task WhenTheOpenSuggestionsAreCounted_ASuggestionInVettingIsLeftOut()
    {
        // Arrange
        Guid open = await RaiseAsync("Opened by vetting");
        SuggestionVettingRequested request = (await RequestsAsync()).ShouldHaveSingleItem();
        await HandleAsync(new SuggestionVettingCompleted(
            open,
            request.VettingId,
            Guid.NewGuid(),
            SuggestionVettingVerdicts.Holds,
            "The premise holds.",
            Reworked: null,
            DateTimeOffset.UtcNow));
        await RaiseAsync("Still in vetting");

        // Act
        HttpResponseMessage response = await _client.GetAsync(new Uri("/api/suggestions?state=open", UriKind.Relative), Ct);

        // Assert
        using JsonDocument page = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        page.RootElement.ShouldSatisfyAllConditions(
            root => root.GetProperty("total").GetInt32().ShouldBe(1),
            root => root.GetProperty("items").EnumerateArray().ShouldHaveSingleItem().GetProperty("id").GetGuid().ShouldBe(open));
    }

    private async Task<Guid> RaiseAsync(string title)
    {
        MetricEntry entry = MetricEntry.Create(
                MetricEntryId.Create("e1").ValueOrThrow(),
                "runs that guessed the test command",
                3m,
                10m,
                [Guid.NewGuid()],
                repositoryId: null)
            .ValueOrThrow();
        SuggestionProposal proposal = new(
            null,
            title,
            "Runs guess the test command.",
            "Add a test command field.",
            ["The template has a test command field."],
            "feature",
            4,
            "S",
            "medium",
            ["e1"]);

        using IServiceScope scope = _factory.Services.CreateScope();
        IntakeResult result = await scope.ServiceProvider.GetRequiredService<VerdictIntake>().TakeInAsync(
            ImprovementRole.Postmortem,
            Guid.NewGuid(),
            new ImprovementVerdict([proposal], [], []),
            [entry],
            new HashSet<SuggestionId>(),
            Ct);
        return result.Raised.ShouldHaveSingleItem().Id.Value;
    }

    // The filing target resolves, so the only refusal left is the suggestion's state.
    private async Task SetEligibleFoundryRepositoryAsync()
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
        MonitoredRepository repository = MonitoredRepository.Create(
            RepositorySlug.Create("owner/foundry").ValueOrThrow(), "github.com", pollInterval: null, position: 0).ValueOrThrow();
        repository.SetEligibility(new RepositoryEligibility.Eligible());
        dbContext.Set<MonitoredRepository>().Add(repository);
        GlobalSettings settings = GlobalSettings.Create();
        settings.UpdateFoundryRepository(repository.Id.Value);
        dbContext.Set<GlobalSettings>().Add(settings);
        await dbContext.SaveChangesAsync(Ct);
    }

    private async Task HandleAsync<TEvent>(TEvent @event) where TEvent : IIntegrationEvent
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IIntegrationEventHandler<TEvent>>().HandleAsync(@event, Ct);
    }

    // Saves a change the way a handler does: the suggestion's events go through the dispatcher into the outbox.
    private async Task ChangeAsync(Guid id, Action<Suggestion> change)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
        SuggestionId suggestionId = SuggestionId.From(id);
        Suggestion suggestion = await dbContext.Set<Suggestion>().SingleAsync(s => s.Id == suggestionId, Ct);
        change(suggestion);
        await scope.ServiceProvider.GetRequiredService<IIntegrationEventDispatcher>().DispatchAsync(suggestion.IntegrationEvents, Ct);
        suggestion.ClearIntegrationEvents();
        await dbContext.SaveChangesAsync(Ct);
    }

    private async Task<Suggestion> ReadAsync(Guid id)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
        SuggestionId suggestionId = SuggestionId.From(id);
        return await dbContext.Set<Suggestion>().AsNoTracking().SingleAsync(s => s.Id == suggestionId, Ct);
    }

    private async Task<List<SuggestionVettingRequested>> RequestsAsync()
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
        List<OutboxMessage> messages = await dbContext.Set<OutboxMessage>().AsNoTracking().ToListAsync(Ct);
        return [.. messages
            .Where(m => m.Type.Contains(nameof(SuggestionVettingRequested), StringComparison.Ordinal))
            .Select(m => JsonSerializer.Deserialize<SuggestionVettingRequested>(m.Payload, OutboxSerializerOptions.Default)!)];
    }
}
