using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Issues.Features.Timeline;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;

using Shouldly;

using Xunit;

using static Foundry.UnitTests.Modules.Issues.Features.Timeline.IssueTimelineComposerTests.TimelineSamples;

namespace Foundry.UnitTests.Modules.Issues.Features.Timeline.IssueTimelineComposerTests;

public sealed class Rounds
{
    [Fact]
    public void TransitionsOfTwoRounds_AreTwoRoundsNewestFirst()
    {
        // Arrange
        TimelineTransition[] log =
        [
            Entered("detected", T0),
            Entered("queued", T0.AddMinutes(1)),
            Entered("checks_pending", T0.AddMinutes(2), cause: "after_run"),
            Entered("revision_queued", T0.AddMinutes(3), round: 2, cause: "failed_checks"),
        ];

        // Act
        IssueTimeline timeline = Compose(log);

        // Assert
        timeline.Rounds.Select(round => (round.Number, round.Cause, round.StartedAt, round.EndedAt, round.Current)).ShouldBe(
        [
            (2, "failed_checks", T0.AddMinutes(3), (DateTimeOffset?)null, true),
            (1, TimelineRound.FirstRunCause, T0, T0.AddMinutes(3), false),
        ]);
    }

    [Fact]
    public void ALaterRoundWithNoTriggerCause_HasNoCause()
    {
        // Arrange
        TimelineTransition[] log = [Entered("detected", T0), Entered("queued", T0.AddMinutes(1), round: 2)];

        // Act
        IssueTimeline timeline = Compose(log);

        // Assert
        timeline.Rounds[0].Cause.ShouldBeNull();
    }

    [Fact]
    public void AnUnknownTriggerCause_PassesThroughAsTheRoundsCause()
    {
        // Arrange
        TimelineTransition[] log =
        [
            Entered("detected", T0),
            Entered("revision_queued", T0.AddMinutes(1), round: 2, cause: "newer_trigger"),
        ];

        // Act
        IssueTimeline timeline = Compose(log);

        // Assert
        timeline.Rounds[0].Cause.ShouldBe("newer_trigger");
    }

    [Fact]
    public void ARoundNumberThatRestarts_IsANewRoundInLogOrder()
    {
        // Arrange
        TimelineTransition[] log =
        [
            Entered("detected", T0),
            Entered("revision_queued", T0.AddMinutes(1), round: 2, cause: "spec_changed"),
            Entered("triage_queued", T0.AddMinutes(2), round: 1),
        ];

        // Act
        IssueTimeline timeline = Compose(log);

        // Assert
        timeline.Rounds.Select(round => round.Number).ShouldBe([1, 2, 1]);
    }

    [Fact]
    public void ARoundsEntries_AreOldestFirst()
    {
        // Arrange
        WorkerRunId first = WorkerRunId.New();
        WorkerRunId second = WorkerRunId.New();
        TimelineTransition[] log =
        [
            Entered("detected", T0),
            Entered("in_progress", T0.AddMinutes(1), runId: first),
            Entered("revision_in_progress", T0.AddMinutes(5), runId: second),
        ];

        // Act
        IssueTimeline timeline = Compose(log, [Run(second, T0.AddMinutes(5)), Run(first, T0.AddMinutes(1))]);

        // Assert
        timeline.Rounds.ShouldHaveSingleItem().Entries.Select(entry => entry.GetType()).ShouldBe(
            [typeof(TimelineEntry.Steps), typeof(TimelineEntry.Run), typeof(TimelineEntry.Run)]);
        timeline.Rounds[0].Entries.OfType<TimelineEntry.Run>().Select(run => run.WorkerRunId).ShouldBe([first.Value, second.Value]);
    }

    [Fact]
    public void ARound_CountsItsRunsAndTheirCost()
    {
        // Arrange
        WorkerRunId first = WorkerRunId.New();
        WorkerRunId second = WorkerRunId.New();
        TimelineTransition[] log =
        [
            Entered("detected", T0),
            Entered("in_progress", T0.AddMinutes(1), runId: first),
            Entered("review_in_progress", T0.AddMinutes(5), runId: second),
        ];

        // Act
        IssueTimeline timeline = Compose(log, [Run(first, T0.AddMinutes(1), cost: 1.25m), Run(second, T0.AddMinutes(5), cost: null)]);

        // Assert
        TimelineRound round = timeline.Rounds.ShouldHaveSingleItem();
        (round.RunCount, round.TotalCostUsd).ShouldBe((2, 1.25m));
    }

    [Fact]
    public void TheFocusRun_IsCarriedThrough()
    {
        // Arrange
        Guid focus = Guid.NewGuid();

        // Act
        IssueTimeline timeline = Compose([Entered("detected", T0)], focusRunId: focus);

        // Assert
        timeline.FocusRunId.ShouldBe(focus);
    }
}
