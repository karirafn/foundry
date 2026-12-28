using System.Text.Json;

using Foundry.Modules.Improvement.Contracts.Events;
using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.Filing;
using Foundry.Modules.Improvement.Domain.Intake;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Improvement.Features.Vetting;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Shared;
using Foundry.Shared.Infrastructure.Outbox;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Modules.Improvement.Vetting;

/// <summary>
/// The startup step that routes open suggestions no vetting run upheld through vetting, against the real database and
/// outbox. A suggestion raised before vetting existed is open with a history that never left vetting; the test reaches
/// that state by rewriting a raised suggestion's rows, as the data stood before the switch-over.
/// </summary>
public sealed class WhenUnvettedSuggestionsAreRouted : IAsyncDisposable
{
    private static readonly DateTimeOffset RaisedAt = new(2026, 11, 1, 9, 0, 0, TimeSpan.Zero);

    private readonly FoundryWebAppFactory _factory;

    public WhenUnvettedSuggestionsAreRouted()
    {
        _factory = new FoundryWebAppFactory();
        _ = _factory.CreateClient();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task AnOpenSuggestionNoVettingUpheld_MovesToVettingWithItsRequestInTheOutbox()
    {
        // Arrange
        Guid id = await SeedUnvettedOpenAsync();

        // Act
        await StartRouterAsync();

        // Assert
        Suggestion stored = await ReadAsync(id);
        SuggestionStateChange change = stored.StateHistory.OrderBy(c => c.ChangedAt).Last();
        SuggestionVettingRequested request = (await RequestsAsync()).ShouldHaveSingleItem();
        stored.ShouldSatisfyAllConditions(
            () => stored.State.ShouldBe(SuggestionState.Vetting),
            () => change.From.ShouldBe(SuggestionState.Open),
            () => change.Reason.ShouldBe("routed through vetting"),
            () => change.WorkerRunId.ShouldBeNull(),
            () => request.SuggestionId.ShouldBe(id),
            () => request.VettingId.ShouldBe(stored.CurrentVettingId!.Value));
    }

    [Fact]
    public async Task AnOpenSuggestionVettingUpheld_StaysOpen()
    {
        // Arrange
        Guid id = await SeedAsync(upheld: true);

        // Act
        await StartRouterAsync();

        // Assert
        (await ReadAsync(id)).State.ShouldBe(SuggestionState.Open);
        (await RequestsAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task AnOpenSuggestionWithAFilingRequestPending_StaysOpen()
    {
        // Arrange
        Guid id = await SeedUnvettedOpenAsync();
        await RequestIssueAsync(id);

        // Act
        await StartRouterAsync();

        // Assert
        (await ReadAsync(id)).State.ShouldBe(SuggestionState.Open);
        (await RequestsAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenTheAppStartsAgain_NothingMoreIsRouted()
    {
        // Arrange
        Guid id = await SeedUnvettedOpenAsync();
        await StartRouterAsync();
        Suggestion routed = await ReadAsync(id);

        // Act
        await StartRouterAsync();

        // Assert
        Suggestion stored = await ReadAsync(id);
        stored.ShouldSatisfyAllConditions(
            () => stored.StateHistory.Count.ShouldBe(routed.StateHistory.Count),
            () => stored.CurrentVettingId.ShouldBe(routed.CurrentVettingId));
        (await RequestsAsync()).ShouldHaveSingleItem();
    }

    private async Task StartRouterAsync()
    {
        UnvettedSuggestionRouter router = ActivatorUtilities.CreateInstance<UnvettedSuggestionRouter>(_factory.Services);
        await router.StartingAsync(Ct);
    }

    private async Task<Guid> SeedUnvettedOpenAsync()
    {
        Guid id = await SeedAsync(upheld: false);

        using IServiceScope scope = _factory.Services.CreateScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
        await dbContext.Database.ExecuteSqlRawAsync(
            "UPDATE suggestions SET state = 'open', current_vetting_id = NULL WHERE state = 'vetting'",
            Ct);
        await dbContext.Database.ExecuteSqlRawAsync(
            "UPDATE suggestion_state_changes SET to_state = 'open' WHERE from_state IS NULL AND to_state = 'vetting'",
            Ct);
        return id;
    }

    // Raised through intake, saved without its vetting request so the outbox holds only what the router queues.
    private async Task<Guid> SeedAsync(bool upheld)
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
        suggestion.ClearIntegrationEvents();

        if (upheld)
        {
            SuggestionVetting.Uphold(suggestion, RaisedAt.AddHours(1));
        }

        using IServiceScope scope = _factory.Services.CreateScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
        dbContext.Set<Suggestion>().Add(suggestion);
        await dbContext.SaveChangesAsync(Ct);
        return suggestion.Id.Value;
    }

    private async Task RequestIssueAsync(Guid id)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
        SuggestionId suggestionId = SuggestionId.From(id);
        Suggestion suggestion = await dbContext.Set<Suggestion>().SingleAsync(s => s.Id == suggestionId, Ct);
        IssueText text = IssueText.Create("Name the test command", "Body").ValueOrThrow();
        suggestion.RequestIssue(text, MonitoredRepositoryId.New(), DateTimeOffset.UtcNow).IsSuccess.ShouldBeTrue();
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
