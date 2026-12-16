using Foundry.Modules.Improvement.Contracts;
using Foundry.Modules.Improvement.Contracts.Events;
using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.Intake;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Improvement.Domain.Vetting;
using Foundry.Modules.Improvement.Features.Intake;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.UnitTests.Modules.Improvement.Features.Suggestions;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

using static Foundry.UnitTests.Modules.Improvement.Domain.IntakeBuilder;
namespace Foundry.UnitTests.Modules.Improvement.Features.VerdictIntakeTests;

public sealed class TakeInAsync : IAsyncDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    private readonly SqliteConnection _connection;
    private readonly StubWorkerRunQueries _workerRunQueries = new();
    private readonly RecordingSuggestionBroadcaster _broadcaster = new();
    private readonly CapturingIntegrationEventDispatcher _dispatcher = new();

    public TakeInAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        using FoundryDbContext setup = CreateDbContext();
        setup.Database.EnsureCreated();
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _connection.DisposeAsync();
    }

    private FoundryDbContext CreateDbContext() =>
        new(new DbContextOptionsBuilder<FoundryDbContext>().UseSqlite(_connection).Options);

    private async Task<IntakeResult> TakeInVerdictAsync(
        ImprovementRole role,
        ImprovementVerdict verdict,
        IReadOnlyList<MetricEntry> entries,
        params SuggestionId[] given)
    {
        await using FoundryDbContext dbContext = CreateDbContext();
        VerdictIntake sut = new(
            dbContext,
            _workerRunQueries,
            _broadcaster.UpdatesFor(dbContext),
            _dispatcher,
            new FixedTimeProvider(Now),
            NullLogger<VerdictIntake>.Instance);
        return await sut.TakeInAsync(role, RoleRunId, verdict, entries, given.ToHashSet(), TestContext.Current.CancellationToken);
    }

    private async Task<Suggestion> ReadAsync(SuggestionId id)
    {
        await using FoundryDbContext dbContext = CreateDbContext();
        return await dbContext.Set<Suggestion>().AsNoTracking().SingleAsync(s => s.Id == id, TestContext.Current.CancellationToken);
    }

    private async Task DismissAsync(SuggestionId id, DateTimeOffset at)
    {
        await using FoundryDbContext dbContext = CreateDbContext();
        Suggestion suggestion = await dbContext.Set<Suggestion>().SingleAsync(s => s.Id == id, TestContext.Current.CancellationToken);
        suggestion.Dismiss(Text("Not now"), at);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private async Task UpholdAsync(SuggestionId id)
    {
        await using FoundryDbContext dbContext = CreateDbContext();
        Suggestion suggestion = await dbContext.Set<Suggestion>().SingleAsync(s => s.Id == id, TestContext.Current.CancellationToken);
        VettingVerdict holds = VettingVerdict.Parse(SuggestionVettingVerdicts.Holds, "The premise holds.", reworked: null)
            .ShouldBeOfType<Result<VettingVerdict>.Success>().Value;
        suggestion.ApplyVettingVerdict(suggestion.CurrentVettingId.ShouldNotBeNull(), Guid.NewGuid(), holds, Now).ShouldBeTrue();
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task WhenAVerdictRaisesASuggestion_StoresItWithItsEvidenceSnapshotAndHistory()
    {
        // Arrange
        Guid runId = Guid.NewGuid();
        MetricEntry entry = Entry("e1", [runId], value: 5m, denominator: 20m);

        // Act
        IntakeResult result = await TakeInVerdictAsync(ImprovementRole.Postmortem, Proposing(Proposal()), [entry]);

        // Assert
        Suggestion stored = await ReadAsync(result.Raised.ShouldHaveSingleItem().Id);
        EvidenceSnapshot snapshot = stored.Sightings.ShouldHaveSingleItem().Evidence.ShouldHaveSingleItem();
        stored.ShouldSatisfyAllConditions(
            () => stored.State.ShouldBe(SuggestionState.Vetting),
            () => stored.Type.ShouldBe(SuggestionType.Feature),
            () => stored.Effort.ShouldBe(Effort.S),
            () => stored.Confidence.ShouldBe(Confidence.Medium),
            () => stored.Benefit.Value.ShouldBe(4),
            () => stored.AcceptanceCriteria.ShouldHaveSingleItem().Value.ShouldBe("The template has a test command field."),
            () => stored.CreatedAt.ShouldBe(Now),
            () => snapshot.Value.ShouldBe(5m),
            () => snapshot.Denominator.ShouldBe(20m),
            () => snapshot.RunIds.ShouldBe([runId]),
            () => stored.Sightings.ShouldHaveSingleItem().WorkerRunId.ShouldBe(RoleRunId),
            () => stored.StateHistory.ShouldHaveSingleItem().To.ShouldBe(SuggestionState.Vetting));
    }

    [Fact]
    public async Task WhenAVerdictRaisesASuggestion_StoresItInVettingAndDispatchesItsVettingRequest()
    {
        // Act
        IntakeResult result = await TakeInVerdictAsync(ImprovementRole.Postmortem, Proposing(Proposal()), [Entry("e1", [Guid.NewGuid()])]);

        // Assert
        Suggestion stored = await ReadAsync(result.Raised.ShouldHaveSingleItem().Id);
        SuggestionVettingRequested request = _dispatcher.DispatchedEvents.OfType<SuggestionVettingRequested>().ShouldHaveSingleItem();
        request.ShouldSatisfyAllConditions(
            () => stored.State.ShouldBe(SuggestionState.Vetting),
            () => request.SuggestionId.ShouldBe(stored.Id.Value),
            () => request.VettingId.ShouldBe(stored.CurrentVettingId.ShouldNotBeNull()),
            () => request.Round.ShouldBe(0));
    }

    [Fact]
    public async Task WhenAVerdictRaisesASuggestion_BroadcastsItsSummaryAfterSaving()
    {
        // Act
        IntakeResult result = await TakeInVerdictAsync(ImprovementRole.Postmortem, Proposing(Proposal()), [Entry("e1", [Guid.NewGuid()])]);

        // Assert
        SuggestionSummary sent = _broadcaster.Sent.ShouldHaveSingleItem();
        sent.ShouldSatisfyAllConditions(
            () => sent.Id.ShouldBe(result.Raised.ShouldHaveSingleItem().Id.Value),
            () => sent.State.ShouldBe("vetting"),
            () => sent.TargetName.ShouldBe("Foundry"),
            () => sent.Sightings.ShouldBe(1));
    }

    [Fact]
    public async Task WhenAVerdictCitesAStoredSuggestion_BroadcastsOnlyThatSuggestion()
    {
        // Arrange
        IntakeResult cited = await TakeInVerdictAsync(ImprovementRole.Postmortem, Proposing(Proposal()), [Entry("e1", [Guid.NewGuid()])]);
        await TakeInVerdictAsync(ImprovementRole.Postmortem, Proposing(Proposal(title: "Another")), [Entry("e1", [Guid.NewGuid()])]);
        SuggestionId id = cited.Raised.ShouldHaveSingleItem().Id;
        int sentBefore = _broadcaster.Sent.Count;

        // Act
        await TakeInVerdictAsync(
            ImprovementRole.Postmortem,
            Citing(new SuggestionCitation(id.Value, ["e2"], null)),
            [Entry("e2", [Guid.NewGuid()])],
            id);

        // Assert
        SuggestionSummary sent = _broadcaster.Sent.Skip(sentBefore).ShouldHaveSingleItem();
        sent.ShouldSatisfyAllConditions(
            () => sent.Id.ShouldBe(id.Value),
            () => sent.Sightings.ShouldBe(2));
    }

    [Fact]
    public async Task WhenADismissedSuggestionIsCitedWithRunsWorkersSaysEndedAfterTheDismissal_StoresItReopenedInVetting()
    {
        // Arrange
        IntakeResult raised = await TakeInVerdictAsync(ImprovementRole.Postmortem, Proposing(Proposal()), [Entry("e1", [Guid.NewGuid()])]);
        SuggestionId id = raised.Raised.ShouldHaveSingleItem().Id;
        await DismissAsync(id, Now.AddDays(-2));
        Guid laterRun = Guid.NewGuid();
        _workerRunQueries.SetRunEndTime(laterRun, Now.AddDays(-1));

        // Act
        await TakeInVerdictAsync(
            ImprovementRole.Retrospective,
            Citing(new SuggestionCitation(id.Value, ["e2"], "It came back.")),
            [Entry("e2", [laterRun])],
            id);

        // Assert
        Suggestion stored = await ReadAsync(id);
        stored.ShouldSatisfyAllConditions(
            () => stored.State.ShouldBe(SuggestionState.Vetting),
            () => stored.ReRaised.ShouldBeTrue(),
            () => stored.SightingCount.ShouldBe(2),
            () => stored.StateHistory.Count.ShouldBe(3));
    }

    [Fact]
    public async Task WhenADismissedSuggestionIsReopened_DispatchesAVettingRequestForIt()
    {
        // Arrange
        IntakeResult raised = await TakeInVerdictAsync(ImprovementRole.Postmortem, Proposing(Proposal()), [Entry("e1", [Guid.NewGuid()])]);
        SuggestionId id = raised.Raised.ShouldHaveSingleItem().Id;
        await DismissAsync(id, Now.AddDays(-2));
        Guid laterRun = Guid.NewGuid();
        _workerRunQueries.SetRunEndTime(laterRun, Now.AddDays(-1));
        int dispatchedBefore = _dispatcher.DispatchedEvents.Count;

        // Act
        await TakeInVerdictAsync(
            ImprovementRole.Retrospective,
            Citing(new SuggestionCitation(id.Value, ["e2"], "It came back.")),
            [Entry("e2", [laterRun])],
            id);

        // Assert
        Suggestion stored = await ReadAsync(id);
        SuggestionVettingRequested request = _dispatcher.DispatchedEvents.Skip(dispatchedBefore)
            .OfType<SuggestionVettingRequested>().ShouldHaveSingleItem();
        request.ShouldSatisfyAllConditions(
            () => request.SuggestionId.ShouldBe(id.Value),
            () => request.VettingId.ShouldBe(stored.CurrentVettingId.ShouldNotBeNull()));
    }

    [Fact]
    public async Task WhenADismissedSuggestionIsCitedWithARunWorkersHasNoEndTimeFor_LeavesItDismissed()
    {
        // Arrange
        IntakeResult raised = await TakeInVerdictAsync(ImprovementRole.Postmortem, Proposing(Proposal()), [Entry("e1", [Guid.NewGuid()])]);
        SuggestionId id = raised.Raised.ShouldHaveSingleItem().Id;
        await DismissAsync(id, Now.AddDays(-2));

        // Act
        IntakeResult result = await TakeInVerdictAsync(
            ImprovementRole.Retrospective,
            Citing(new SuggestionCitation(id.Value, ["e2"], "It came back.")),
            [Entry("e2", [Guid.NewGuid()])],
            id);

        // Assert
        result.Drops.ShouldHaveSingleItem().Reason.ShouldBe(IntakeDropReason.EvidenceNotNewer);
        (await ReadAsync(id)).State.ShouldBe(SuggestionState.Dismissed);
    }

    [Fact]
    public async Task WhenAnOpenSuggestionIsNotGivenToTheRole_StillCountsTowardsStale()
    {
        // Arrange
        IntakeResult raised = await TakeInVerdictAsync(ImprovementRole.Postmortem, Proposing(Proposal()), [Entry("e1")]);
        SuggestionId id = raised.Raised.ShouldHaveSingleItem().Id;
        await UpholdAsync(id);

        // Act
        await TakeInVerdictAsync(ImprovementRole.Retrospective, Proposing(), []);

        // Assert
        (await ReadAsync(id)).UncitedRetrospectiveVerdicts.ShouldBe(1);
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
