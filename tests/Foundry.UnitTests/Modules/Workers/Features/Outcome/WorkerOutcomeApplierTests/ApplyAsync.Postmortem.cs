using System.Text.Json.Nodes;

using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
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
    private const string PostmortemContainerId = "container-postmortem";

    private static readonly PostmortemFact[] PostmortemFacts =
    [
        new("i1", "Transition: entered revision_queued (round 1).", null, []),
        new("i2", "Run tool errors.", 3m, [Guid.NewGuid()]),
    ];

    private static readonly PostmortemSuggestionRef[] PostmortemSuggestions = [new("s1", Guid.NewGuid()), new("s2", Guid.NewGuid())];

    private FinishedIssueDispatch SeedActivePostmortemRun()
    {
        FinishedIssueDispatch finished = new(
            IssueId.New(),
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
        StartingRun starting = StartingRun.BeginForFinishedIssue(
            finished,
            WorkerRunId.New(),
            WorkerRole.Postmortem,
            "image:tag",
            new RunModel(demand: null, string.Empty, string.Empty),
            foundryCommit: null);
        starting.RecordSuppliedPostmortemFacts(PostmortemFacts);
        starting.RecordSuppliedPostmortemSuggestions(PostmortemSuggestions);

        using FoundryDbContext db = CreateDbContext();
        db.Set<WorkerRun>().Add(starting.Activate(
            Foundry.Modules.Workers.Domain.ValueObjects.ContainerId.From(PostmortemContainerId),
            branchName: null,
            finished.MonitoredRepositoryId));
        db.SaveChanges();
        return finished;
    }

    private static WorkerOutcome.PostmortemCompleted PostmortemCompletedOutcome() =>
        new(
            PostmortemVerdict.TryParse(JsonNode.Parse(
                """{"diagnosis": {"category": "unclear_spec", "summary": "The issue named the wrong file.", "evidence": ["i1"]}, "friction": []}""")!
                .AsObject()).ShouldNotBeNull(),
            ContainerOutput: null,
            Summary: null);

    [Fact]
    public async Task WhenAPostmortemCompletes_PublishesPostmortemRunCompletedWithTheSuppliedFactsInsteadOfWorkerRunCompleted()
    {
        // Arrange
        FinishedIssueDispatch finished = SeedActivePostmortemRun();
        CapturingIntegrationEventDispatcher dispatcher = new();
        await using FoundryDbContext db = CreateDbContext();
        ActiveRun activeRun = await db.Set<ActiveRun>().SingleAsync(TestContext.Current.CancellationToken);
        WorkerOutcomeApplier sut = BuildApplier(db, new RecordingOrchestrator(), dispatcher);

        // Act
        await sut.ApplyAsync(PostmortemCompletedOutcome(), activeRun, RunVerdict.Done([]), TestContext.Current.CancellationToken);

        // Assert
        PostmortemRunCompleted completed = dispatcher.Captured.OfType<PostmortemRunCompleted>().ShouldHaveSingleItem();
        completed.ShouldSatisfyAllConditions(
            () => completed.IssueId.ShouldBe(finished.IssueId.Value),
            () => completed.WorkerRunId.ShouldBe(activeRun.Id),
            () => completed.RepositoryId.ShouldBe(finished.MonitoredRepositoryId.Value),
            () => completed.Diagnosis.Category.ShouldBe("unclear_spec"),
            () => completed.Diagnosis.Evidence.ShouldBe(["i1"]),
            () => completed.Suggestion.ShouldBeNull(),
            () => completed.Facts.Select(f => f.Id).ShouldBe(["i1", "i2"]),
            () => dispatcher.Captured.OfType<WorkerRunCompleted>().ShouldBeEmpty());
    }

    [Fact]
    public async Task WhenAPostmortemCompletesWithASighting_PublishesTheSightingAndTheSuppliedSuggestions()
    {
        // Arrange
        SeedActivePostmortemRun();
        CapturingIntegrationEventDispatcher dispatcher = new();
        await using FoundryDbContext db = CreateDbContext();
        ActiveRun activeRun = await db.Set<ActiveRun>().SingleAsync(TestContext.Current.CancellationToken);
        WorkerOutcomeApplier sut = BuildApplier(db, new RecordingOrchestrator(), dispatcher);
        WorkerOutcome.PostmortemCompleted outcome = new(
            PostmortemVerdict.TryParse(JsonNode.Parse(
                """{"diagnosis": {"category": "missing_tool", "summary": "No linter.", "evidence": ["i1"]}, "friction": [], "sighting": {"suggestionId": "s2", "evidence": ["i2"]}}""")!
                .AsObject()).ShouldNotBeNull(),
            ContainerOutput: null,
            Summary: null);

        // Act
        await sut.ApplyAsync(outcome, activeRun, RunVerdict.Done([]), TestContext.Current.CancellationToken);

        // Assert
        PostmortemRunCompleted completed = dispatcher.Captured.OfType<PostmortemRunCompleted>().ShouldHaveSingleItem();
        completed.ShouldSatisfyAllConditions(
            () => completed.Sighting.ShouldNotBeNull().SuggestionId.ShouldBe("s2"),
            () => completed.Sighting.ShouldNotBeNull().Evidence.ShouldBe(["i2"]),
            () => completed.Suggestions.ShouldBe(PostmortemSuggestions));
    }

    [Fact]
    public async Task WhenAPostmortemCompletes_CompletesTheRunWithoutABranchAndStopsItsContainer()
    {
        // Arrange
        SeedActivePostmortemRun();
        RecordingOrchestrator orchestrator = new();
        await using FoundryDbContext db = CreateDbContext();
        ActiveRun activeRun = await db.Set<ActiveRun>().SingleAsync(TestContext.Current.CancellationToken);
        WorkerOutcomeApplier sut = BuildApplier(db, orchestrator);

        // Act
        await sut.ApplyAsync(PostmortemCompletedOutcome(), activeRun, RunVerdict.Done([]), TestContext.Current.CancellationToken);

        // Assert
        await using FoundryDbContext assertDb = CreateDbContext();
        CompletedRun run = (await assertDb.Set<WorkerRun>().SingleAsync(TestContext.Current.CancellationToken))
            .ShouldBeOfType<CompletedRun>();
        run.ShouldSatisfyAllConditions(
            () => run.Role.ShouldBe(WorkerRole.Postmortem),
            () => run.BranchName.ShouldBeNull(),
            () => run.PullRequestUrl.ShouldBeNull(),
            () => run.VerdictStatus.ShouldBe(RunVerdictStatus.Done),
            () => orchestrator.StopAndRemoveCalls.ShouldBe([PostmortemContainerId]));
    }

    [Fact]
    public async Task WhenAPostmortemVerdictIsInvalid_FailsTheRunAsVerdictInvalidAndPublishesNoDiagnosis()
    {
        // Arrange
        SeedActivePostmortemRun();
        CapturingIntegrationEventDispatcher dispatcher = new();
        await using FoundryDbContext db = CreateDbContext();
        ActiveRun activeRun = await db.Set<ActiveRun>().SingleAsync(TestContext.Current.CancellationToken);
        WorkerOutcomeApplier sut = BuildApplier(db, new RecordingOrchestrator(), dispatcher);
        WorkerOutcome outcome = new WorkerOutcome.Failure(
            new FailureReason.VerdictInvalid(FailureReason.VerdictInvalid.InvalidDetail),
            ContainerOutput: null,
            Summary: null);

        // Act
        await sut.ApplyAsync(outcome, activeRun, RunVerdict.Invalid(), TestContext.Current.CancellationToken);

        // Assert
        await using FoundryDbContext assertDb = CreateDbContext();
        FailedRun run = (await assertDb.Set<WorkerRun>().SingleAsync(TestContext.Current.CancellationToken))
            .ShouldBeOfType<FailedRun>();
        run.ShouldSatisfyAllConditions(
            () => run.Reason.ShouldBeOfType<FailureReason.VerdictInvalid>(),
            () => dispatcher.Captured.OfType<PostmortemRunCompleted>().ShouldBeEmpty());
    }
}
