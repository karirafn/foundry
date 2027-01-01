using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.Postmortems;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Improvement.Features.Intake;
using Foundry.Modules.Improvement.Features.Postmortems;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Modules.Workers.Features.Postmortems;
using Foundry.Testing;
using Foundry.UnitTests.Modules.Improvement.Features.Suggestions;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

using static Foundry.UnitTests.Modules.Improvement.Domain.IntakeBuilder;

namespace Foundry.UnitTests.Modules.Improvement.Features.Postmortems.PostmortemRunCompletedHandlerTests;

public sealed class HandleAsync : IAsyncDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    private readonly SqliteConnection _connection;

    private readonly StubWorkerRunQueries _runs = new();

    public HandleAsync()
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

    private async Task TakeInAsync(PostmortemRunCompleted @event)
    {
        await using FoundryDbContext dbContext = CreateDbContext();
        VerdictIntake intake = new(
            dbContext,
            _runs,
            new RecordingSuggestionBroadcaster().UpdatesFor(dbContext),
            new CapturingIntegrationEventDispatcher(),
            new FixedTimeProvider(Now),
            NullLogger<VerdictIntake>.Instance);
        PostmortemRunCompletedHandler sut = new(
            dbContext,
            intake,
            new PostmortemRecords(dbContext, new CapturingIntegrationEventDispatcher()),
            NullLogger<PostmortemRunCompletedHandler>.Instance);
        await sut.HandleAsync(@event, TestContext.Current.CancellationToken);
    }

    private async Task<List<Diagnosis>> ReadDiagnosesAsync()
    {
        await using FoundryDbContext dbContext = CreateDbContext();
        return await dbContext.Set<Diagnosis>().AsNoTracking().ToListAsync(TestContext.Current.CancellationToken);
    }

    private async Task<List<Suggestion>> ReadSuggestionsAsync()
    {
        await using FoundryDbContext dbContext = CreateDbContext();
        return await dbContext.Set<Suggestion>().AsNoTracking().ToListAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task WhenTheVerdictIsValid_StoresTheDiagnosisWithASnapshotOfTheCitedFact()
    {
        // Arrange
        Guid runBehindFact = Guid.NewGuid();
        PostmortemRunCompleted @event = Completed(facts: [new PostmortemFact("i1", "Run timed out", 1m, [runBehindFact])]);

        // Act
        await TakeInAsync(@event);

        // Assert
        Diagnosis diagnosis = (await ReadDiagnosesAsync()).ShouldHaveSingleItem();
        EvidenceSnapshot snapshot = diagnosis.Evidence.ShouldHaveSingleItem();
        diagnosis.ShouldSatisfyAllConditions(
            () => diagnosis.IssueId.ShouldBe(@event.IssueId),
            () => diagnosis.WorkerRunId.ShouldBe(@event.WorkerRunId.Value),
            () => diagnosis.Category.ShouldBe(DiagnosisCategory.MissingTool),
            () => diagnosis.Friction.ShouldBe(["missing_tool: no linter"]),
            () => snapshot.Definition.ShouldBe("Run timed out"),
            () => snapshot.RunIds.ShouldBe([runBehindFact]));
    }

    [Fact]
    public async Task WhenTheVerdictCitesAReviewReasonFact_StoresASnapshotOfThatFact()
    {
        // Arrange
        Guid reviewRun = Guid.NewGuid();
        FinishedIssueDispatch issue = new(
            IssueId.From(Guid.NewGuid()),
            7,
            "Title",
            "owner/repo",
            new Uri("https://example.test/owner/repo.git"),
            MonitoredRepositoryId.New(),
            new WorkerProvider.GitHub(),
            "https://example.test/api/issues/7",
            [],
            [],
            false);
        IssueRunFact review = new(
            reviewRun,
            "review",
            IssueRunFact.CompletedOutcome,
            null,
            "done",
            [],
            0,
            0.5m,
            Now,
            [],
            [new ReviewReason.MissingTests("The error path is untested.")]);
        IReadOnlyList<PostmortemFact> facts = PostmortemInput.Build(issue, [review], []).Facts;
        string reasonId = facts.Single(fact => fact.Definition.StartsWith("Missing tests", StringComparison.Ordinal)).Id;

        // Act
        await TakeInAsync(Completed(evidence: [reasonId], facts: facts));

        // Assert
        EvidenceSnapshot snapshot = (await ReadDiagnosesAsync()).ShouldHaveSingleItem().Evidence.ShouldHaveSingleItem();
        snapshot.ShouldSatisfyAllConditions(
            () => snapshot.Definition.ShouldBe($"Missing tests of run {reviewRun}: The error path is untested."),
            () => snapshot.RunIds.ShouldBe([reviewRun]));
    }

    [Fact]
    public async Task WhenTheVerdictProposesASuggestion_StoresItThroughTheIntake()
    {
        // Act
        await TakeInAsync(Completed(suggestion: Suggestion()));

        // Assert
        Suggestion stored = (await ReadSuggestionsAsync()).ShouldHaveSingleItem();
        stored.Title.Value.ShouldBe("Install the linter in the worker image");
    }

    [Fact]
    public async Task WhenTheCompletionIsRedelivered_StoresOneDiagnosis()
    {
        // Arrange
        PostmortemRunCompleted @event = Completed(suggestion: Suggestion());
        await TakeInAsync(@event);

        // Act
        await TakeInAsync(@event);

        // Assert
        (await ReadDiagnosesAsync()).ShouldHaveSingleItem();
        (await ReadSuggestionsAsync()).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task WhenTheDiagnosisCitesAFactTheRunWasNotGiven_StoresNeitherTheDiagnosisNorTheSuggestion()
    {
        // Act
        await TakeInAsync(Completed(evidence: ["i9"], suggestion: Suggestion()));

        // Assert
        (await ReadDiagnosesAsync()).ShouldBeEmpty();
        (await ReadSuggestionsAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenTheVerdictIsValid_EndsTheIssuesRecordCompleted()
    {
        // Arrange
        PostmortemRunCompleted @event = Completed();
        PostmortemId id = await StoreRunningRecordAsync(@event);

        // Act
        await TakeInAsync(@event);

        // Assert
        (await ReadRecordAsync(id)).Status.ShouldBe(PostmortemStatus.Completed);
    }

    [Fact]
    public async Task WhenTheVerdictIsRejected_EndsTheIssuesRecordFailedAsVerdictInvalid()
    {
        // Arrange
        PostmortemRunCompleted @event = Completed(evidence: ["i9"]);
        PostmortemId id = await StoreRunningRecordAsync(@event);

        // Act
        await TakeInAsync(@event);

        // Assert
        Postmortem postmortem = await ReadRecordAsync(id);
        (postmortem.Status, postmortem.FailureCategory).ShouldBe((PostmortemStatus.Failed, "verdict_invalid"));
    }

    [Fact]
    public async Task WhenTheVerdictSightsASuppliedOpenSuggestion_RecordsTheSighting()
    {
        // Arrange
        Suggestion open = await StoreAsync(RaiseOpen(Entry("i1")));

        // Act
        await TakeInAsync(Completed(sighting: new PostmortemSighting("s1", ["i1"], null), suggestions: [new PostmortemSuggestionRef("s1", open.Id.Value)]));

        // Assert
        Suggestion stored = (await ReadSuggestionsAsync()).ShouldHaveSingleItem();
        stored.ShouldSatisfyAllConditions(
            () => stored.Id.ShouldBe(open.Id),
            () => stored.Sightings.Count.ShouldBe(2),
            () => stored.SightingCount.ShouldBe(2));
    }

    [Fact]
    public async Task WhenTheVerdictSightsAShortIdTheRunWasNotSupplied_DropsTheSighting()
    {
        // Arrange
        Suggestion open = await StoreAsync(RaiseOpen(Entry("i1")));

        // Act
        await TakeInAsync(Completed(sighting: new PostmortemSighting("s2", ["i1"], null), suggestions: [new PostmortemSuggestionRef("s1", open.Id.Value)]));

        // Assert
        (await ReadSuggestionsAsync()).ShouldHaveSingleItem().Sightings.Count.ShouldBe(1);
    }

    [Fact]
    public async Task WhenTheVerdictHasASuggestionAndASighting_KeepsTheSightingDropsTheSuggestionAndCompletes()
    {
        // Arrange
        Suggestion open = await StoreAsync(RaiseOpen(Entry("i1")));
        PostmortemRunCompleted @event = Completed(
            suggestion: Suggestion(),
            sighting: new PostmortemSighting("s1", ["i1"], null),
            suggestions: [new PostmortemSuggestionRef("s1", open.Id.Value)]);
        PostmortemId id = await StoreRunningRecordAsync(@event);

        // Act
        await TakeInAsync(@event);

        // Assert
        Suggestion stored = (await ReadSuggestionsAsync()).ShouldHaveSingleItem();
        stored.ShouldSatisfyAllConditions(
            () => stored.Id.ShouldBe(open.Id),
            () => stored.Sightings.Count.ShouldBe(2));
        (await ReadDiagnosesAsync()).ShouldHaveSingleItem();
        (await ReadRecordAsync(id)).Status.ShouldBe(PostmortemStatus.Completed);
    }

    [Fact]
    public async Task WhenTheVerdictSightsADismissedSuggestionWithANewerRunAndAReason_ReopensItIntoVetting()
    {
        // Arrange
        Suggestion dismissed = RaiseOpen(Entry("i1"));
        dismissed.Dismiss(Text("Not worth it"), Now.AddDays(-2)).ShouldBeTrue();
        await StoreAsync(dismissed);
        Guid newerRun = Guid.NewGuid();
        _runs.SetRunEndTime(newerRun, Now.AddDays(-1));

        // Act
        await TakeInAsync(Completed(
            facts: [new PostmortemFact("i1", "Run timed out", 1m, [newerRun])],
            sighting: new PostmortemSighting("s1", ["i1"], "The linter is still missing."),
            suggestions: [new PostmortemSuggestionRef("s1", dismissed.Id.Value)]));

        // Assert
        (await ReadSuggestionsAsync()).ShouldHaveSingleItem().State.ShouldBe(SuggestionState.Vetting);
    }

    [Fact]
    public async Task WhenTheVerdictSightsADismissedSuggestionWithoutAReason_LeavesItDismissed()
    {
        // Arrange
        Suggestion dismissed = RaiseOpen(Entry("i1"));
        dismissed.Dismiss(Text("Not worth it"), Now.AddDays(-2)).ShouldBeTrue();
        await StoreAsync(dismissed);
        Guid newerRun = Guid.NewGuid();
        _runs.SetRunEndTime(newerRun, Now.AddDays(-1));

        // Act
        await TakeInAsync(Completed(
            facts: [new PostmortemFact("i1", "Run timed out", 1m, [newerRun])],
            sighting: new PostmortemSighting("s1", ["i1"], null),
            suggestions: [new PostmortemSuggestionRef("s1", dismissed.Id.Value)]));

        // Assert
        (await ReadSuggestionsAsync()).ShouldHaveSingleItem().State.ShouldBe(SuggestionState.Dismissed);
    }

    private async Task<Suggestion> StoreAsync(Suggestion suggestion)
    {
        await using FoundryDbContext dbContext = CreateDbContext();
        dbContext.Set<Suggestion>().Add(suggestion);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        return suggestion;
    }

    private async Task<PostmortemId> StoreRunningRecordAsync(PostmortemRunCompleted @event)
    {
        Postmortem postmortem = Postmortem.Request(PostmortemId.New(), @event.IssueId, Guid.NewGuid(), Now.AddHours(-1));
        postmortem.Start(@event.WorkerRunId.Value);
        await using FoundryDbContext dbContext = CreateDbContext();
        dbContext.Set<Postmortem>().Add(postmortem);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        return postmortem.Id;
    }

    private async Task<Postmortem> ReadRecordAsync(PostmortemId id)
    {
        await using FoundryDbContext dbContext = CreateDbContext();
        return await dbContext.Set<Postmortem>().AsNoTracking().SingleAsync(p => p.Id == id, TestContext.Current.CancellationToken);
    }

    private static PostmortemRunCompleted Completed(
        IReadOnlyList<string>? evidence = null,
        PostmortemSuggestion? suggestion = null,
        IReadOnlyList<PostmortemFact>? facts = null,
        PostmortemSighting? sighting = null,
        IReadOnlyList<PostmortemSuggestionRef>? suggestions = null) =>
        new(
            Guid.NewGuid(),
            WorkerRunId.New(),
            Guid.NewGuid(),
            new PostmortemDiagnosis(
                "missing_tool",
                "The worker had no linter, so each run guessed the style rules.",
                evidence ?? ["i1"],
                [new PostmortemFriction("missing_tool", "no linter")]),
            suggestion,
            sighting,
            facts ?? [new PostmortemFact("i1", "Run timed out", 1m, [Guid.NewGuid()])],
            suggestions ?? [],
            Now);

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static PostmortemSuggestion Suggestion() =>
        new(
            TargetsRepository: false,
            "Install the linter in the worker image",
            "Runs guess the style rules.",
            "Add the linter to the image.",
            ["Given a run, when it lints, then the linter exists."],
            "feature",
            4,
            "S",
            "medium",
            ["i1"]);
}
