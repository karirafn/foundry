using System.Text.Json.Nodes;

using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Outcome;
using Foundry.Modules.Workers.Features.Verdicts;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Outcome.WorkerOutcomeApplierTests;

public sealed partial class ApplyAsync
{
    private const string RetrospectiveContainerId = "container-retrospective";
    private const string SourceCommit = "0123456789abcdef0123456789abcdef01234567";

    private static readonly Guid AuditId = Guid.Parse("4b0b1f3e-2a1c-4f63-9a0e-2a4b5c6d7e8f");

    private void SeedActiveRetrospectiveRun(RetrospectiveSourceFacts? source)
    {
        StartingRun starting = StartingRun.BeginWithoutIssue(
            AuditId,
            WorkerRunId.New(),
            WorkerRole.Retrospective,
            "image:tag",
            new RunModel(demand: null, string.Empty, string.Empty),
            foundryCommit: SourceCommit);
        if (source is not null)
        {
            starting.RecordSuppliedSource(source);
        }

        using FoundryDbContext db = CreateDbContext();
        db.Set<WorkerRun>().Add(starting.Activate(
            Foundry.Modules.Workers.Domain.ValueObjects.ContainerId.From(RetrospectiveContainerId),
            branchName: null,
            monitoredRepositoryId: null));
        db.SaveChanges();
    }

    private static string RetrospectiveSuggestion(string title, string files) =>
        $$"""
        {"target": "foundry", "title": "{{title}}", "summary": "s", "change": "c",
         "acceptanceCriteria": ["Given a, when b, then c"], "type": "refactor", "benefit": 3,
         "effort": "S", "confidence": "high", "evidence": ["failures.by_role"], "files": {{files}}}
        """;

    private static WorkerOutcome.RetrospectiveCompleted RetrospectiveCompletedOutcome(params string[] suggestions) =>
        RetrospectiveCompletedOutcome(suggestions, withdrawals: "[]");

    private static WorkerOutcome.RetrospectiveCompleted RetrospectiveCompletedOutcome(string[] suggestions, string withdrawals) =>
        new(
            RetrospectiveVerdict.TryParse(JsonNode.Parse(
                $$"""
                {"summary": "Two patterns.", "friction": [], "suggestions": [{{string.Join(", ", suggestions)}}],
                 "sightings": [{"suggestionId": "s1", "evidence": ["failures.by_role"]}],
                 "withdrawals": {{withdrawals}}, "reverts": []}
                """)!.AsObject()).ShouldNotBeNull(),
            ContainerOutput: null,
            Summary: null);

    [Fact]
    public async Task WhenAnImplementedWithdrawalNamesAPathNotInTheTree_DropsItAndCountsItAsDroppedByThePathCheck()
    {
        // Arrange
        SeedActiveRetrospectiveRun(new RetrospectiveSourceFacts(SourceCommit, ["src/A.cs"]));
        CapturingIntegrationEventDispatcher dispatcher = new();
        await using FoundryDbContext db = CreateDbContext();
        ActiveRun activeRun = await db.Set<ActiveRun>().SingleAsync(TestContext.Current.CancellationToken);
        WorkerOutcomeApplier sut = BuildApplier(db, new RecordingOrchestrator(), dispatcher);

        // Act
        await sut.ApplyAsync(
            RetrospectiveCompletedOutcome(
                [],
                withdrawals: """
                    [{"suggestionId": "s2", "kind": "implemented", "files": ["src/A.cs"], "note": "A.cs does it."},
                     {"suggestionId": "s3", "kind": "implemented", "files": ["src/Gone.cs"], "note": "Gone.cs does it."}]
                    """),
            activeRun,
            RunVerdict.Done([]),
            TestContext.Current.CancellationToken);

        // Assert
        RetrospectiveRunCompleted completed = dispatcher.Captured.OfType<RetrospectiveRunCompleted>().ShouldHaveSingleItem();
        completed.ShouldSatisfyAllConditions(
            () => completed.Withdrawals.Select(w => w.SuggestionId).ShouldBe(["s2"]),
            () => completed.Withdrawals[0].Files.ShouldBe(["src/A.cs"]),
            () => completed.Withdrawals[0].Note.ShouldBe("A.cs does it."),
            () => completed.DroppedByPathCheck.ShouldBe(1));
    }

    [Fact]
    public async Task WhenARetrospectiveCompletes_PublishesRetrospectiveRunCompletedForItsAuditWithThePathCheckApplied()
    {
        // Arrange
        SeedActiveRetrospectiveRun(new RetrospectiveSourceFacts(SourceCommit, ["src/A.cs"]));
        CapturingIntegrationEventDispatcher dispatcher = new();
        await using FoundryDbContext db = CreateDbContext();
        ActiveRun activeRun = await db.Set<ActiveRun>().SingleAsync(TestContext.Current.CancellationToken);
        WorkerOutcomeApplier sut = BuildApplier(db, new RecordingOrchestrator(), dispatcher);

        // Act
        await sut.ApplyAsync(
            RetrospectiveCompletedOutcome(
                RetrospectiveSuggestion("Kept", """["src/A.cs"]"""),
                RetrospectiveSuggestion("Missing path", """["src/Gone.cs"]""")),
            activeRun,
            RunVerdict.Done([]),
            TestContext.Current.CancellationToken);

        // Assert
        RetrospectiveRunCompleted completed = dispatcher.Captured.OfType<RetrospectiveRunCompleted>().ShouldHaveSingleItem();
        completed.ShouldSatisfyAllConditions(
            () => completed.AuditId.ShouldBe(AuditId),
            () => completed.WorkerRunId.ShouldBe(activeRun.Id),
            () => completed.Commit.ShouldBe(SourceCommit),
            () => completed.Summary.ShouldBe("Two patterns."),
            () => completed.Suggestions.Select(s => s.Title).ShouldBe(["Kept"]),
            () => completed.Sightings.ShouldHaveSingleItem().SuggestionId.ShouldBe("s1"),
            () => completed.DroppedByPathCheck.ShouldBe(1),
            () => dispatcher.Captured.OfType<WorkerRunCompleted>().ShouldBeEmpty());
    }

    [Fact]
    public async Task WhenARetrospectiveThatReadNoSourceNamesFiles_DropsThatSuggestion()
    {
        // Arrange
        SeedActiveRetrospectiveRun(source: null);
        CapturingIntegrationEventDispatcher dispatcher = new();
        await using FoundryDbContext db = CreateDbContext();
        ActiveRun activeRun = await db.Set<ActiveRun>().SingleAsync(TestContext.Current.CancellationToken);
        WorkerOutcomeApplier sut = BuildApplier(db, new RecordingOrchestrator(), dispatcher);

        // Act
        await sut.ApplyAsync(
            RetrospectiveCompletedOutcome(RetrospectiveSuggestion("Names a file", """["src/A.cs"]""")),
            activeRun,
            RunVerdict.Done([]),
            TestContext.Current.CancellationToken);

        // Assert
        RetrospectiveRunCompleted completed = dispatcher.Captured.OfType<RetrospectiveRunCompleted>().ShouldHaveSingleItem();
        completed.ShouldSatisfyAllConditions(
            () => completed.Commit.ShouldBeNull(),
            () => completed.Suggestions.ShouldBeEmpty(),
            () => completed.DroppedByPathCheck.ShouldBe(1));
    }

    [Fact]
    public async Task WhenARetrospectiveCompletes_CompletesTheRunWithoutABranchAndStopsItsContainer()
    {
        // Arrange
        SeedActiveRetrospectiveRun(source: null);
        RecordingOrchestrator orchestrator = new();
        await using FoundryDbContext db = CreateDbContext();
        ActiveRun activeRun = await db.Set<ActiveRun>().SingleAsync(TestContext.Current.CancellationToken);
        WorkerOutcomeApplier sut = BuildApplier(db, orchestrator);

        // Act
        await sut.ApplyAsync(RetrospectiveCompletedOutcome(), activeRun, RunVerdict.Done([]), TestContext.Current.CancellationToken);

        // Assert
        await using FoundryDbContext assertDb = CreateDbContext();
        CompletedRun run = (await assertDb.Set<WorkerRun>().SingleAsync(TestContext.Current.CancellationToken))
            .ShouldBeOfType<CompletedRun>();
        run.ShouldSatisfyAllConditions(
            () => run.Role.ShouldBe(WorkerRole.Retrospective),
            () => run.IssueId.ShouldBeNull(),
            () => run.BranchName.ShouldBeNull(),
            () => orchestrator.StopAndRemoveCalls.ShouldBe([RetrospectiveContainerId]));
    }

    [Fact]
    public async Task WhenARetrospectiveFailsOnAnInvalidCredential_PublishesWorkerAuthenticationFailedWithoutAnIssue()
    {
        // Arrange
        SeedActiveRetrospectiveRun(source: null);
        CapturingIntegrationEventDispatcher dispatcher = new();
        await using FoundryDbContext db = CreateDbContext();
        ActiveRun activeRun = await db.Set<ActiveRun>().SingleAsync(TestContext.Current.CancellationToken);
        WorkerOutcomeApplier sut = BuildApplier(db, new RecordingOrchestrator(), dispatcher);

        // Act
        await sut.ApplyAsync(
            new WorkerOutcome.Failure(new FailureReason.AuthInvalid(), ContainerOutput: null, Summary: null),
            activeRun,
            TestContext.Current.CancellationToken);

        // Assert
        WorkerAuthenticationFailed failed = dispatcher.Captured.OfType<WorkerAuthenticationFailed>().ShouldHaveSingleItem();
        failed.ShouldSatisfyAllConditions(
            () => failed.WorkerRunId.ShouldBe(activeRun.Id),
            () => failed.IssueId.ShouldBeNull());
    }

    [Fact]
    public async Task WhenARetrospectiveFailsOnExhaustedCredits_PublishesWorkerCreditsExhaustedWithoutAnIssue()
    {
        // Arrange
        SeedActiveRetrospectiveRun(source: null);
        CapturingIntegrationEventDispatcher dispatcher = new();
        await using FoundryDbContext db = CreateDbContext();
        ActiveRun activeRun = await db.Set<ActiveRun>().SingleAsync(TestContext.Current.CancellationToken);
        WorkerOutcomeApplier sut = BuildApplier(db, new RecordingOrchestrator(), dispatcher);

        // Act
        await sut.ApplyAsync(
            new WorkerOutcome.Failure(new FailureReason.CreditsExhausted(), ContainerOutput: null, Summary: null),
            activeRun,
            TestContext.Current.CancellationToken);

        // Assert
        WorkerCreditsExhausted exhausted = dispatcher.Captured.OfType<WorkerCreditsExhausted>().ShouldHaveSingleItem();
        exhausted.IssueId.ShouldBeNull();
    }
}
