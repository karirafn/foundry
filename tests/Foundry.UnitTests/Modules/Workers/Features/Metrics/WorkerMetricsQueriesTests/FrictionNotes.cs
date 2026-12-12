using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Metrics.WorkerMetricsQueriesTests;

public sealed class FrictionNotes : WorkerMetricsQueriesFixture
{
    [Fact]
    public async Task AWindowThatDoesNotEndAfterItStartsIsRejected()
    {
        // Act & Assert
        await Should.ThrowAsync<ArgumentException>(() => Sut.GetFrictionNotesAsync(T0, T0, Ct));
    }

    [Fact]
    public async Task NotesGroupedByCategoryNumberAsTheFrictionFiguresOfTheSameWindow()
    {
        // Arrange
        await CompleteAsync(
            Active(),
            T0,
            verdict: RunVerdict.Done([Item(FrictionCategory.MissingTool), Item(FrictionCategory.MissingTool), Item(FrictionCategory.SlowFeedback)]));
        await FailAsync(Active(WorkerRole.Triage), T0.AddHours(1), verdict: RunVerdict.Done([Item(FrictionCategory.Environment)]));
        await CompleteAsync(Active(), WindowStart, verdict: RunVerdict.Done([Item(FrictionCategory.Other)]));
        await CompleteAsync(Active(), WindowStart.AddTicks(-1), verdict: RunVerdict.Done([Item(FrictionCategory.Other)]));
        await FailAsync(Active(), WindowEnd, verdict: RunVerdict.Done([Item(FrictionCategory.UnclearSpec)]));
        await CompleteAsync(Active(), T0, verdict: RunVerdict.Missing());

        // Act
        IReadOnlyList<FrictionNote> notes = await Sut.GetFrictionNotesAsync(WindowStart, WindowEnd, Ct);
        WorkerRunMetrics metrics = await MetricsAsync();

        // Assert
        FrictionCategoryTokens.All
            .Select(token => notes.Count(note => note.Category == token))
            .ShouldBe(FrictionCategoryTokens.All.Select(token => (int)Metric(metrics, WorkerMetricIds.Friction(token)).Value!.Value));
        notes.Count.ShouldBe(5);
    }

    [Fact]
    public async Task ANoteCarriesItsRunsIdRoleIssueRepositoryAndTerminalTime()
    {
        // Arrange
        IssueId issueId = IssueId.New();
        ActiveRun active = Active(WorkerRole.Triage, issueId);
        await FailAsync(active, T0, verdict: RunVerdict.Done([FrictionItem.TryCreate(FrictionCategory.SlowFeedback, "The tests took ten minutes.")!]));

        // Act
        IReadOnlyList<FrictionNote> notes = await Sut.GetFrictionNotesAsync(WindowStart, WindowEnd, Ct);

        // Assert
        notes.ShouldBe([
            new FrictionNote(
                active.Id,
                WorkerRole.Triage.Name,
                issueId.Value,
                active.PreparedRepositoryId,
                "slow_feedback",
                "The tests took ten minutes.",
                T0),
        ]);
    }

    [Fact]
    public async Task ARunWithNoRecordedFrictionYieldsNoNotes()
    {
        // Arrange
        await CompleteAsync(Active(), T0, verdict: RunVerdict.Missing());

        // Act
        IReadOnlyList<FrictionNote> notes = await Sut.GetFrictionNotesAsync(WindowStart, WindowEnd, Ct);

        // Assert
        notes.ShouldBeEmpty();
    }

    private static FrictionItem Item(FrictionCategory category) => FrictionItem.TryCreate(category, "Had to guess.")!;
}
