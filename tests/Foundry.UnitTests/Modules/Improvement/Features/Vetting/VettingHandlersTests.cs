using Foundry.Modules.Improvement.Contracts.Events;
using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Improvement.Features.Vetting;
using Foundry.UnitTests.Modules.Improvement.Features.Retrospectives;
using Foundry.UnitTests.Modules.Improvement.Features.Suggestions;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

using static Foundry.UnitTests.Modules.Improvement.Domain.IntakeBuilder;

namespace Foundry.UnitTests.Modules.Improvement.Features.Vetting;

public sealed class VettingHandlersTests : RetrospectiveDatabase
{
    private static readonly DateTimeOffset VerdictAt = RaisedAt.AddHours(2);
    private static readonly Guid VettingRun = Guid.Parse("0196f0a2-0000-7000-8000-00000000000b");

    private readonly CapturingIntegrationEventDispatcher _dispatcher = new();

    private async Task<Suggestion> StoreInVettingAsync()
    {
        Suggestion suggestion = RaiseOpen(Entry("e1"));
        suggestion.EnterVetting(RaisedAt.AddHours(1), "routed through vetting", workerRunId: null).ShouldBeTrue();
        await StoreAsync(suggestion);
        return suggestion;
    }

    private async Task CompleteAsync(SuggestionVettingCompleted @event)
    {
        await using FoundryDbContext dbContext = CreateDbContext();
        SuggestionVettingCompletedHandler handler = new(
            dbContext,
            new RecordingSuggestionBroadcaster().UpdatesFor(dbContext),
            _dispatcher,
            NullLogger<SuggestionVettingCompletedHandler>.Instance);
        await handler.HandleAsync(@event, Ct);
    }

    private async Task FailAsync(SuggestionVettingFailed @event)
    {
        await using FoundryDbContext dbContext = CreateDbContext();
        SuggestionVettingFailedHandler handler = new(
            dbContext,
            new RecordingSuggestionBroadcaster().UpdatesFor(dbContext),
            _dispatcher,
            NullLogger<SuggestionVettingFailedHandler>.Instance);
        await handler.HandleAsync(@event, Ct);
    }

    private static SuggestionVettingCompleted Completed(Suggestion suggestion, Guid vettingId, string verdict, SuggestionVettingRework? reworked = null) =>
        new(suggestion.Id.Value, vettingId, VettingRun, verdict, "The vetter's reason.", reworked, VerdictAt);

    [Fact]
    public async Task WhenTheVerdictHolds_TheStoredSuggestionOpensWithTheRun()
    {
        // Arrange
        Suggestion suggestion = await StoreInVettingAsync();

        // Act
        await CompleteAsync(Completed(suggestion, suggestion.CurrentVettingId!.Value, SuggestionVettingVerdicts.Holds));

        // Assert
        Suggestion stored = (await ReadSuggestionsAsync()).ShouldHaveSingleItem();
        stored.State.ShouldBe(SuggestionState.Open);
        stored.StateHistory.OrderBy(c => c.ChangedAt).Last().WorkerRunId.ShouldBe(VettingRun);
    }

    [Fact]
    public async Task WhenTheVerdictIsRework_TheNewVersionIsStoredBesideTheFirst()
    {
        // Arrange
        Suggestion suggestion = await StoreInVettingAsync();
        SuggestionVettingRework reworked = new(
            "Reworked title", "Reworked summary", "Reworked change", ["Reworked criterion"], SuggestionVettingTargets.Foundry, []);

        // Act
        await CompleteAsync(Completed(suggestion, suggestion.CurrentVettingId!.Value, SuggestionVettingVerdicts.Rework, reworked));

        // Assert
        Suggestion stored = (await ReadSuggestionsAsync()).ShouldHaveSingleItem();
        stored.ShouldSatisfyAllConditions(
            () => stored.State.ShouldBe(SuggestionState.Vetting),
            () => stored.Versions.Select(v => v.Round).Order().ShouldBe([0, 1]),
            () => stored.Versions.Single(v => v.Round == 1).VettingRunId.ShouldBe(VettingRun),
            () => stored.Title.Value.ShouldBe("Reworked title"),
            () => stored.CurrentVettingId.ShouldNotBe(suggestion.CurrentVettingId),
            () => _dispatcher.DispatchedEvents.OfType<SuggestionVettingRequested>().ShouldHaveSingleItem()
                .ShouldBe(new SuggestionVettingRequested(stored.Id.Value, stored.CurrentVettingId!.Value, 1)));
    }

    [Fact]
    public async Task WhenTheVerdictIsForAnotherRequest_NothingChanges()
    {
        // Arrange
        await StoreInVettingAsync();
        Suggestion suggestion = (await ReadSuggestionsAsync()).Single();

        // Act
        await CompleteAsync(Completed(suggestion, Guid.NewGuid(), SuggestionVettingVerdicts.Holds));

        // Assert
        (await ReadSuggestionsAsync()).ShouldHaveSingleItem().State.ShouldBe(SuggestionState.Vetting);
    }

    [Fact]
    public async Task WhenTheVerdictDoesNotBuild_ItSpendsAnAttempt()
    {
        // Arrange
        Suggestion suggestion = await StoreInVettingAsync();

        // Act
        await CompleteAsync(Completed(suggestion, suggestion.CurrentVettingId!.Value, SuggestionVettingVerdicts.Rework, reworked: null));

        // Assert
        Suggestion stored = (await ReadSuggestionsAsync()).ShouldHaveSingleItem();
        stored.State.ShouldBe(SuggestionState.Vetting);
        stored.VettingAttempts.ShouldBe(1);
    }

    [Fact]
    public async Task WhenTheRunFails_TheAttemptIsStored()
    {
        // Arrange
        Suggestion suggestion = await StoreInVettingAsync();

        // Act
        await FailAsync(new SuggestionVettingFailed(
            suggestion.Id.Value, suggestion.CurrentVettingId!.Value, VettingRun, "timeout", "The run timed out.", IsHold: false, VerdictAt));

        // Assert
        Suggestion stored = (await ReadSuggestionsAsync()).ShouldHaveSingleItem();
        stored.VettingAttempts.ShouldBe(1);
        stored.CurrentVettingId.ShouldNotBe(suggestion.CurrentVettingId);
        _dispatcher.DispatchedEvents.OfType<SuggestionVettingRequested>().ShouldHaveSingleItem().VettingId.ShouldBe(stored.CurrentVettingId!.Value);
    }

    [Fact]
    public async Task WhenTheFailureIsForAnUnknownSuggestion_NothingIsStored()
    {
        // Act
        await FailAsync(new SuggestionVettingFailed(
            Guid.NewGuid(), Guid.NewGuid(), VettingRun, "timeout", "The run timed out.", IsHold: false, VerdictAt));

        // Assert
        (await ReadSuggestionsAsync()).ShouldBeEmpty();
    }
}
