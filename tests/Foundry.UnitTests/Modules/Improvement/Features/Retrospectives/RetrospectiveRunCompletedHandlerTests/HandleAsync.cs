using Foundry.Modules.Improvement.Contracts;
using Foundry.Modules.Improvement.Domain.Audits;
using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Improvement.Features.Intake;
using Foundry.Modules.Improvement.Features.Retrospectives;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Testing;
using Foundry.UnitTests.Modules.Improvement.Features.Suggestions;
using Foundry.WebApi.Persistence;

using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

using static Foundry.UnitTests.Modules.Improvement.Domain.IntakeBuilder;
namespace Foundry.UnitTests.Modules.Improvement.Features.Retrospectives.RetrospectiveRunCompletedHandlerTests;

public sealed class HandleAsync : RetrospectiveDatabase
{
    private static readonly DateTimeOffset CompletedAt = OpenedAt.AddHours(1);
    private static readonly Guid RunBehindE1 = Guid.NewGuid();
    private static readonly MetricEntry E1 = Entry("e1", [RunBehindE1]);

    private readonly RecordingAuditBroadcaster _broadcaster = new();

    private async Task CompleteAsync(RetrospectiveRunCompleted @event)
    {
        await using FoundryDbContext dbContext = CreateDbContext();
        VerdictIntake intake = new(
            dbContext,
            new StubWorkerRunQueries(),
            new RecordingSuggestionBroadcaster().UpdatesFor(dbContext),
            new CapturingIntegrationEventDispatcher(),
            new FixedTimeProvider(CompletedAt),
            NullLogger<VerdictIntake>.Instance);
        RetrospectiveRunCompletedHandler sut = new(
            dbContext,
            intake,
            _broadcaster.UpdatesFor(dbContext),
            NullLogger<RetrospectiveRunCompletedHandler>.Instance);
        await sut.HandleAsync(@event, Ct);
    }

    [Fact]
    public async Task WhenTheVerdictIsTakenIn_CompletesTheAuditWithTheCounts()
    {
        // Arrange
        Suggestion cited = RaiseOpen(Entry("e0"));
        Suggestion withdrawn = RaiseOpen(Entry("e0"));
        Suggestion merged = RaiseOpen(Entry("e0"));
        merged.MarkIssueCreated(7, "https://github.com/owner/repo/issues/7", triggerLabelApplied: true, OpenedAt.AddDays(-3)).ShouldBeTrue();
        merged.MarkMerged(OpenedAt.AddDays(-2), pullRequestUrl: null).ShouldBeTrue();
        await StoreAsync(cited, withdrawn, merged);
        Guid repositoryId = Guid.NewGuid();
        Audit audit = await OpenAuditAsync([E1], [cited.Id.Value, withdrawn.Id.Value, merged.Id.Value], [repositoryId]);

        RetrospectiveRunCompleted @event = Completed(
            audit,
            suggestions: [Suggested("foundry"), Suggested(repositoryId.ToString()), Suggested(Guid.NewGuid().ToString())],
            sightings: [new RetrospectiveSighting(cited.Id.Value.ToString(), ["e1"], null), new RetrospectiveSighting("s-9", ["e1"], null)],
            withdrawals: [new RetrospectiveWithdrawal(withdrawn.Id.Value.ToString(), "resolved", ["e1"], null, [], null)],
            reverts: [Suggested("foundry", revertOf: merged.Id.Value.ToString())],
            droppedByPathCheck: 2);

        // Act
        await CompleteAsync(@event);

        // Assert
        Audit completed = await ReadAuditAsync(audit.Id);
        completed.ShouldSatisfyAllConditions(
            () => completed.Status.ShouldBe(AuditStatus.Completed),
            () => completed.EndedAt.ShouldBe(CompletedAt),
            () => completed.Commit.ShouldBe("abc123"),
            () => completed.WorkerRunId.ShouldBe(@event.WorkerRunId.Value),
            () => completed.Counts.ShouldBe(new AuditCounts(New: 2, Resighted: 1, Withdrawn: 1, Reverts: 1, Dropped: 4)));
    }

    [Fact]
    public async Task WhenTheVerdictIsTakenIn_StoresItsSummaryAndFriction()
    {
        // Arrange
        Audit audit = await OpenAuditAsync([E1]);
        RetrospectiveRunCompleted @event = Completed(audit) with
        {
            Summary = "Clones of large repositories time out.",
            Friction = [new RetrospectiveFriction("environment", "Slow clone"), new RetrospectiveFriction("other", "Packet was large")],
        };

        // Act
        await CompleteAsync(@event);

        // Assert
        Audit completed = await ReadAuditAsync(audit.Id);
        completed.ShouldSatisfyAllConditions(
            () => completed.Summary.ShouldBe("Clones of large repositories time out."),
            () => completed.Friction.ShouldBe([new AuditFriction("environment", "Slow clone"), new AuditFriction("other", "Packet was large")]));
    }

    [Fact]
    public async Task WhenAFrictionNoteIsWhitespace_CompletesTheAuditWithTheNote()
    {
        // Arrange
        Audit audit = await OpenAuditAsync([E1]);

        // Act
        await CompleteAsync(Completed(audit) with { Friction = [new RetrospectiveFriction("other", " ")] });

        // Assert
        Audit completed = await ReadAuditAsync(audit.Id);
        completed.ShouldSatisfyAllConditions(
            () => completed.Status.ShouldBe(AuditStatus.Completed),
            () => completed.Friction.ShouldBe([new AuditFriction("other", " ")]));
    }

    [Fact]
    public async Task WhenTheVerdictReportsNoFriction_StoresAnEmptyList()
    {
        // Arrange
        Audit audit = await OpenAuditAsync([E1]);

        // Act
        await CompleteAsync(Completed(audit) with { Friction = [] });

        // Assert
        (await ReadAuditAsync(audit.Id)).Friction.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenSuggestionsAreRaised_TheyKeepTheirTargetFilesAndRevert()
    {
        // Arrange
        Suggestion merged = RaiseOpen(Entry("e0"));
        merged.MarkIssueCreated(7, "https://github.com/owner/repo/issues/7", triggerLabelApplied: true, OpenedAt.AddDays(-3)).ShouldBeTrue();
        merged.MarkMerged(OpenedAt.AddDays(-2), pullRequestUrl: null).ShouldBeTrue();
        await StoreAsync(merged);
        Guid repositoryId = Guid.NewGuid();
        Audit audit = await OpenAuditAsync([E1], [merged.Id.Value], [repositoryId]);

        // Act
        await CompleteAsync(Completed(
            audit,
            suggestions:
            [
                Suggested("foundry", title: "Foundry change", files: ["src/A.cs"]),
                Suggested(repositoryId.ToString(), title: "Repository change"),
            ],
            reverts: [Suggested("foundry", title: "Undo the merged change", revertOf: merged.Id.Value.ToString())]));

        // Assert
        List<Suggestion> stored = await ReadSuggestionsAsync();
        Suggestion foundry = stored.Single(s => s.Title.Value == "Foundry change");
        Suggestion repository = stored.Single(s => s.Title.Value == "Repository change");
        Suggestion revert = stored.Single(s => s.Title.Value == "Undo the merged change");
        stored.ShouldSatisfyAllConditions(
            () => foundry.TargetRepositoryId.ShouldBeNull(),
            () => foundry.Files.ShouldBe(["src/A.cs"]),
            () => repository.TargetRepositoryId.ShouldBe(MonitoredRepositoryId.From(repositoryId)),
            () => repository.Files.ShouldBeEmpty(),
            () => revert.RevertOf.ShouldBe(merged.Id),
            () => foundry.RevertOf.ShouldBeNull());
    }

    [Fact]
    public async Task WhenACitedSuggestionWasNotInTheAuditsInput_DropsTheCitation()
    {
        // Arrange
        Suggestion notGiven = RaiseOpen(Entry("e0"));
        await StoreAsync(notGiven);
        Audit audit = await OpenAuditAsync([E1]);

        // Act
        await CompleteAsync(Completed(audit, sightings: [new RetrospectiveSighting(notGiven.Id.Value.ToString(), ["e1"], null)]));

        // Assert
        Audit completed = await ReadAuditAsync(audit.Id);
        completed.Counts.ShouldBe(new AuditCounts(New: 0, Resighted: 0, Withdrawn: 0, Reverts: 0, Dropped: 1));
        (await ReadSuggestionsAsync()).ShouldHaveSingleItem().Sightings.Count.ShouldBe(1);
    }

    [Fact]
    public async Task WhenASuggestionCitesAnEntryNotInThePacket_DropsIt()
    {
        // Arrange
        Audit audit = await OpenAuditAsync([E1]);

        // Act
        await CompleteAsync(Completed(audit, suggestions: [Suggested("foundry", evidence: ["e9"])]));

        // Assert
        (await ReadSuggestionsAsync()).ShouldBeEmpty();
        (await ReadAuditAsync(audit.Id)).Counts!.Dropped.ShouldBe(1);
    }

    [Fact]
    public async Task WhenTheCompletionIsRedelivered_TakesTheVerdictInOnce()
    {
        // Arrange
        Audit audit = await OpenAuditAsync([E1]);
        RetrospectiveRunCompleted @event = Completed(audit, suggestions: [Suggested("foundry")]);
        await CompleteAsync(@event);

        // Act
        await CompleteAsync(@event with { CompletedAt = CompletedAt.AddHours(1) });

        // Assert
        (await ReadSuggestionsAsync()).ShouldHaveSingleItem();
        Audit completed = await ReadAuditAsync(audit.Id);
        completed.ShouldSatisfyAllConditions(
            () => completed.EndedAt.ShouldBe(CompletedAt),
            () => completed.Counts!.New.ShouldBe(1));
    }

    [Fact]
    public async Task WhenTheAuditCompletes_PushesItsCompletedSnapshotWithTheCounts()
    {
        // Arrange
        Audit audit = await OpenAuditAsync([E1]);

        // Act
        await CompleteAsync(Completed(audit, suggestions: [Suggested("foundry")]));

        // Assert
        AuditSnapshot pushed = _broadcaster.Sent.ShouldHaveSingleItem();
        pushed.ShouldSatisfyAllConditions(
            () => pushed.Status.ShouldBe("completed"),
            () => pushed.Result.ShouldBe("completed"),
            () => pushed.EndedAt.ShouldBe(CompletedAt),
            () => pushed.Counts.ShouldBe(new AuditSnapshotCounts(New: 1, Resighted: 0, Withdrawn: 0, Reverts: 0, Dropped: 0)),
            () => pushed.Summary.ShouldBe("Runs time out on large repositories."),
            () => pushed.Friction.ShouldBe([new AuditSnapshotFriction("environment", "slow clone")]),
            () => pushed.FailedDuring.ShouldBeNull());
    }

    [Fact]
    public async Task WhenTheAuditHasFailed_TakesNothingIn()
    {
        // Arrange
        Audit audit = await OpenAuditAsync([E1]);
        await using (FoundryDbContext dbContext = CreateDbContext())
        {
            Audit stored = await dbContext.Set<Audit>().FindAsync([audit.Id], Ct) ?? throw new InvalidOperationException();
            stored.Fail(Guid.NewGuid(), "timed_out", null, OpenedAt.AddMinutes(30));
            await dbContext.SaveChangesAsync(Ct);
        }

        // Act
        await CompleteAsync(Completed(audit, suggestions: [Suggested("foundry")]));

        // Assert
        (await ReadSuggestionsAsync()).ShouldBeEmpty();
        (await ReadAuditAsync(audit.Id)).Status.ShouldBe(AuditStatus.Failed);
        _broadcaster.Sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenTheAuditDoesNotExist_TakesNothingIn()
    {
        // Arrange
        Audit notStored = Audit.Open(AuditId.New(), default, (await OpenAuditAsync()).Input, OpenedAt);

        // Act
        await CompleteAsync(Completed(notStored, suggestions: [Suggested("foundry")]));

        // Assert
        (await ReadSuggestionsAsync()).ShouldBeEmpty();
    }

    private static RetrospectiveRunCompleted Completed(
        Audit audit,
        IReadOnlyList<RetrospectiveSuggestion>? suggestions = null,
        IReadOnlyList<RetrospectiveSighting>? sightings = null,
        IReadOnlyList<RetrospectiveWithdrawal>? withdrawals = null,
        IReadOnlyList<RetrospectiveSuggestion>? reverts = null,
        int droppedByPathCheck = 0) =>
        new(
            audit.Id.Value,
            WorkerRunId.New(),
            "abc123",
            "Runs time out on large repositories.",
            [new RetrospectiveFriction("environment", "slow clone")],
            suggestions ?? [],
            sightings ?? [],
            withdrawals ?? [],
            reverts ?? [],
            droppedByPathCheck,
            CompletedAt);

    private static RetrospectiveSuggestion Suggested(
        string target,
        string title = "Raise the clone timeout",
        IReadOnlyList<string>? files = null,
        IReadOnlyList<string>? evidence = null,
        string? revertOf = null) =>
        new(
            target,
            title,
            "Clones of large repositories time out.",
            "Raise the clone timeout to ten minutes.",
            ["Given a large repository, when it clones, then it does not time out."],
            "feature",
            4,
            "S",
            "medium",
            evidence ?? ["e1"],
            files ?? [],
            revertOf);
}
