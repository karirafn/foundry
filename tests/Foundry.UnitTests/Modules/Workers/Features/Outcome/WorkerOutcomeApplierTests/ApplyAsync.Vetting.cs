using System.Text.Json.Nodes;

using Foundry.Modules.Improvement.Contracts.Events;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Outcome;
using Foundry.Modules.Workers.Features.Verdicts;
using Foundry.WebApi.Persistence;

using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Outcome.WorkerOutcomeApplierTests;

public sealed partial class ApplyAsync
{
    private static readonly Guid VettedSuggestionId = Guid.Parse("5e6f7a8b-9c0d-4e1f-8a2b-3c4d5e6f7a8b");
    private static readonly Guid VettingRequestId = Guid.Parse("8b7a6f5e-4d3c-4b2a-9f8e-7d6c5b4a3f2e");

    private async Task<WorkerRunId> SeedActiveVettingRunAsync()
    {
        WorkerRunId runId = WorkerRunId.New();
        StartingRun starting = StartingRun.BeginVetting(
            VettedSuggestionId,
            VettingRequestId,
            runId,
            WorkerRole.Vetting,
            "image:tag",
            new RunModel(demand: null, string.Empty, string.Empty),
            foundryCommit: null);
        starting.RecordSuppliedEvidenceIds(["e1"]);
        PendingVetting served = PendingVetting.Request(VettedSuggestionId, 1, VettingRequestId, DateTimeOffset.UtcNow);
        served.Start(runId);
        PendingVetting nextRound = PendingVetting.Request(VettedSuggestionId, 2, Guid.NewGuid(), DateTimeOffset.UtcNow);

        await using FoundryDbContext db = CreateDbContext();
        db.Set<WorkerRun>().Add(starting.Activate(
            Foundry.Modules.Workers.Domain.ValueObjects.ContainerId.From("container-vetting"),
            branchName: null,
            monitoredRepositoryId: null));
        db.Set<PendingVetting>().AddRange(served, nextRound);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return runId;
    }

    private static WorkerOutcome.VettingCompleted VettingCompletedOutcome(string json) =>
        new(VettingVerdict.TryParse(JsonNode.Parse(json)!.AsObject()).ShouldNotBeNull(), ContainerOutput: null, Summary: null);

    [Fact]
    public async Task WhenAVettingCompletes_PublishesItsVerdictForTheSuggestionAndRequest()
    {
        // Arrange
        WorkerRunId runId = await SeedActiveVettingRunAsync();
        CapturingIntegrationEventDispatcher dispatcher = new();
        await using FoundryDbContext db = CreateDbContext();
        ActiveRun activeRun = await db.Set<ActiveRun>().SingleAsync(TestContext.Current.CancellationToken);
        WorkerOutcomeApplier sut = BuildApplier(db, new RecordingOrchestrator(), dispatcher);

        // Act
        await sut.ApplyAsync(
            VettingCompletedOutcome(
                """
                {"verdict": "rework", "reason": "Half holds.", "files": ["src/A.cs"], "friction": [],
                 "reworked": {"title": "t", "summary": "s", "change": "c", "acceptanceCriteria": ["Given a, when b, then c"],
                              "target": "foundry", "evidence": ["e1"]}}
                """),
            activeRun,
            RunVerdict.Done([]),
            TestContext.Current.CancellationToken);

        // Assert
        SuggestionVettingCompleted completed = dispatcher.Captured.OfType<SuggestionVettingCompleted>().ShouldHaveSingleItem();
        completed.ShouldSatisfyAllConditions(
            () => completed.SuggestionId.ShouldBe(VettedSuggestionId),
            () => completed.VettingId.ShouldBe(VettingRequestId),
            () => completed.WorkerRunId.ShouldBe(runId.Value),
            () => completed.Verdict.ShouldBe(SuggestionVettingVerdicts.Rework),
            () => completed.Reason.ShouldBe("Half holds."),
            () => completed.Reworked.ShouldNotBeNull().Title.ShouldBe("t"),
            () => completed.Reworked.ShouldNotBeNull().Evidence.ShouldBe(["e1"]));
    }

    [Fact]
    public async Task WhenAVettingCompletes_EndsTheRequestItServedAndKeepsOthers()
    {
        // Arrange
        await SeedActiveVettingRunAsync();
        await using FoundryDbContext db = CreateDbContext();
        ActiveRun activeRun = await db.Set<ActiveRun>().SingleAsync(TestContext.Current.CancellationToken);
        WorkerOutcomeApplier sut = BuildApplier(db, new RecordingOrchestrator(), new CapturingIntegrationEventDispatcher());

        // Act
        await sut.ApplyAsync(
            VettingCompletedOutcome("""{"verdict": "holds", "reason": "It holds.", "files": [], "friction": []}"""),
            activeRun,
            RunVerdict.Done([]),
            TestContext.Current.CancellationToken);

        // Assert
        await using FoundryDbContext assertDb = CreateDbContext();
        (await assertDb.Set<WorkerRun>().SingleAsync(TestContext.Current.CancellationToken)).ShouldBeOfType<CompletedRun>();
        (await assertDb.Set<PendingVetting>().SingleAsync(TestContext.Current.CancellationToken)).Round.ShouldBe(2);
    }
}
