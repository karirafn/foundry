using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.Intake;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Improvement.Features.Intake;
using Foundry.Testing;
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
        VerdictIntake sut = new(dbContext, _workerRunQueries, new FixedTimeProvider(Now), NullLogger<VerdictIntake>.Instance);
        return await sut.TakeInAsync(role, verdict, entries, given.ToHashSet(), TestContext.Current.CancellationToken);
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
            () => stored.State.ShouldBe(SuggestionState.Open),
            () => stored.Type.ShouldBe(SuggestionType.Feature),
            () => stored.Effort.ShouldBe(Effort.S),
            () => stored.Confidence.ShouldBe(Confidence.Medium),
            () => stored.Benefit.Value.ShouldBe(4),
            () => stored.AcceptanceCriteria.ShouldHaveSingleItem().Value.ShouldBe("The template has a test command field."),
            () => stored.CreatedAt.ShouldBe(Now),
            () => snapshot.Value.ShouldBe(5m),
            () => snapshot.Denominator.ShouldBe(20m),
            () => snapshot.RunIds.ShouldBe([runId]),
            () => stored.StateHistory.ShouldHaveSingleItem().To.ShouldBe(SuggestionState.Open));
    }

    [Fact]
    public async Task WhenADismissedSuggestionIsCitedWithRunsWorkersSaysEndedAfterTheDismissal_StoresItReopened()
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
            () => stored.State.ShouldBe(SuggestionState.Open),
            () => stored.ReRaised.ShouldBeTrue(),
            () => stored.SightingCount.ShouldBe(2),
            () => stored.StateHistory.Count.ShouldBe(3));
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
