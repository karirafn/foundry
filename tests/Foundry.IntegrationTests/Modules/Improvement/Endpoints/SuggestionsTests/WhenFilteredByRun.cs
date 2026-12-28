using System.Net;
using System.Text.Json;

using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.Intake;
using Foundry.Modules.Improvement.Domain.ValueObjects;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Modules.Improvement.Endpoints.SuggestionsTests;

/// <summary>
/// The suggestion list filtered to what one role run changed, through real wiring and the real database. A first
/// audit raises four suggestions, a second audit withdraws one of them, and the audit under test raises one,
/// re-sights one and withdraws one. Vetting upholds every raised suggestion in a run of its own.
/// </summary>
public sealed class WhenFilteredByRun : IAsyncLifetime, IAsyncDisposable
{
    private static readonly DateTimeOffset RaisedAt = new(2026, 11, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid FirstAuditRun = Guid.Parse("0196f0a2-0000-7000-8000-000000000101");
    private static readonly Guid EarlierAuditRun = Guid.Parse("0196f0a2-0000-7000-8000-000000000102");
    private static readonly Guid AuditRun = Guid.Parse("0196f0a2-0000-7000-8000-000000000103");

    private readonly FoundryWebAppFactory _factory;
    private readonly HttpClient _client;

    private Guid _resighted;
    private Guid _withdrawn;
    private Guid _untouched;
    private Guid _withdrawnEarlier;
    private Guid _raised;

    public WhenFilteredByRun()
    {
        _factory = new FoundryWebAppFactory();
        _client = _factory.CreateClient();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    async ValueTask IAsyncLifetime.InitializeAsync()
    {
        IReadOnlyList<Guid> earlier = await TakeInAsync(
            ImprovementRole.Retrospective,
            FirstAuditRun,
            RaisedAt,
            proposals: ["Re-sighted", "Withdrawn", "Untouched", "Withdrawn earlier"]);
        (_resighted, _withdrawn, _untouched, _withdrawnEarlier) = (earlier[0], earlier[1], earlier[2], earlier[3]);

        await TakeInAsync(
            ImprovementRole.Retrospective,
            EarlierAuditRun,
            RaisedAt.AddDays(1),
            withdrawals: [_withdrawnEarlier]);

        _raised = (await TakeInAsync(
            ImprovementRole.Retrospective,
            AuditRun,
            RaisedAt.AddDays(2),
            proposals: ["Raised"],
            citations: [_resighted],
            withdrawals: [_withdrawn]))[0];
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task WhenTheChangeIsRaised_ReturnsOnlyWhatTheRunRaised()
    {
        // Act
        Guid[] ids = await ListIdsAsync($"/api/suggestions?run={AuditRun}&change=raised");

        // Assert
        ids.ShouldBe([_raised]);
    }

    [Fact]
    public async Task WhenTheChangeIsResighted_ReturnsOnlyWhatTheRunCountedASightingOfWithoutRaisingIt()
    {
        // Act
        Guid[] ids = await ListIdsAsync($"/api/suggestions?run={AuditRun}&change=resighted");

        // Assert
        ids.ShouldBe([_resighted]);
    }

    [Fact]
    public async Task WhenTheChangeIsWithdrawn_ReturnsOnlyWhatTheRunWithdrew()
    {
        // Act
        Guid[] ids = await ListIdsAsync($"/api/suggestions?run={AuditRun}&change=withdrawn");

        // Assert
        ids.ShouldBe([_withdrawn]);
    }

    [Fact]
    public async Task WhenOnlyTheRunIsGiven_ReturnsEverythingTheRunChangedAndNothingAnEarlierRunChanged()
    {
        // Act
        Guid[] ids = await ListIdsAsync($"/api/suggestions?run={AuditRun}");

        // Assert
        ids.ShouldSatisfyAllConditions(
            () => ids.ShouldBe([_raised, _resighted, _withdrawn], ignoreOrder: true),
            () => ids.ShouldNotContain(_untouched),
            () => ids.ShouldNotContain(_withdrawnEarlier));
    }

    [Fact]
    public async Task WhenAnEarlierRunIsGiven_ReturnsWhatThatRunWithdrew()
    {
        // Act
        Guid[] ids = await ListIdsAsync($"/api/suggestions?run={EarlierAuditRun}&change=withdrawn");

        // Assert
        ids.ShouldBe([_withdrawnEarlier]);
    }

    [Fact]
    public async Task WhenCombinedWithAState_ReturnsOnlyTheRunsChangesInThatState()
    {
        // Act
        Guid[] ids = await ListIdsAsync($"/api/suggestions?run={AuditRun}&state=withdrawn");

        // Assert
        ids.ShouldBe([_withdrawn]);
    }

    [Theory]
    [InlineData("/api/suggestions?change=raised")]
    [InlineData("/api/suggestions?run=not-a-run")]
    [InlineData("/api/suggestions?run=0196f0a2-0000-7000-8000-000000000103&change=gone")]
    public async Task WhenTheRunFilterIsInvalid_ReturnsBadRequest(string url)
    {
        // Act
        HttpResponseMessage response = await _client.GetAsync(new Uri(url, UriKind.Relative), Ct);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    private async Task<Guid[]> ListIdsAsync(string url)
    {
        HttpResponseMessage response = await _client.GetAsync(new Uri(url, UriKind.Relative), Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        using JsonDocument page = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return [.. page.RootElement.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid())];
    }

    /// <summary>
    /// Takes in one verdict of <paramref name="runId"/> against every stored suggestion, the way verdict intake does,
    /// and returns the ids of the suggestions it raised in proposal order.
    /// </summary>
    private async Task<IReadOnlyList<Guid>> TakeInAsync(
        ImprovementRole role,
        Guid runId,
        DateTimeOffset at,
        string[]? proposals = null,
        Guid[]? citations = null,
        Guid[]? withdrawals = null)
    {
        // Each verdict cites an entry with a run no earlier verdict cited, so a citation counts as a sighting.
        MetricEntry entry = MetricEntry.Create(
                MetricEntryId.Create("e1").ValueOrThrow(),
                "runs that guessed the test command",
                3m,
                10m,
                [Guid.NewGuid()],
                repositoryId: null)
            .ValueOrThrow();

        using IServiceScope scope = _factory.Services.CreateScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
        List<Suggestion> stored = await dbContext.Set<Suggestion>().ToListAsync(Ct);

        IntakeResult result = SuggestionIntake.TakeIn(
            new ImprovementVerdict(
                [.. (proposals ?? []).Select(title => Proposal(title))],
                [.. (citations ?? []).Select(id => new SuggestionCitation(id, ["e1"], ReRaiseReason: null))],
                [.. (withdrawals ?? []).Select(id => new SuggestionWithdrawalRequest(id, WithdrawalKind.Resolved, ["e1"], null))]),
            new IntakeContext(
                role,
                runId,
                [entry],
                stored.Select(s => s.Id).ToHashSet(),
                stored,
                new Dictionary<Guid, DateTimeOffset>(),
                at));
        result.Drops.ShouldBeEmpty();

        // Vetting upholds each raised suggestion in a run of its own, so a later verdict may withdraw it.
        foreach (Suggestion raised in result.Raised)
        {
            SuggestionVetting.Uphold(raised, at);
        }

        dbContext.Set<Suggestion>().AddRange(result.Raised);
        await dbContext.SaveChangesAsync(Ct);

        Dictionary<string, Guid> raisedByTitle = result.Raised.ToDictionary(s => s.Title.Value, s => s.Id.Value);
        return [.. (proposals ?? []).Select(title => raisedByTitle[title])];
    }

    private static SuggestionProposal Proposal(string title) =>
        new(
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
}
