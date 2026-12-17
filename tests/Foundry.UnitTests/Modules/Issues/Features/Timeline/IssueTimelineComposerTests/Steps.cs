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

public sealed class Steps
{
    [Fact]
    public void ConsecutiveCodeSteps_FoldIntoOneEntryWithTheirTotalDuration()
    {
        // Arrange
        WorkerRunId runId = WorkerRunId.New();
        TimelineTransition[] log =
        [
            Entered("detected", T0),
            Entered("in_progress", T0.AddMinutes(1), runId: runId),
            Entered("rebase_pending", T0.AddMinutes(10), cause: "after_run"),
            Entered("checks_pending", T0.AddMinutes(11), cause: "after_run"),
            Entered("review_queued", T0.AddMinutes(20), cause: "passed"),
            Entered("review_in_progress", T0.AddMinutes(25), runId: WorkerRunId.New()),
        ];

        // Act
        IssueTimeline timeline = Compose(log, [Run(runId, T0.AddMinutes(1))]);

        // Assert
        TimelineEntry.Steps folded = timeline.Rounds[0].Entries.OfType<TimelineEntry.Steps>().Last();
        folded.ShouldBe(new TimelineEntry.Steps(
            T0.AddMinutes(10),
            T0.AddMinutes(25),
            15 * 60_000,
            [new TimelineStepLoop(
                [new TimelineStep("rebase_pending", "after_run"), new TimelineStep("checks_pending", "after_run"), new TimelineStep("review_queued", "passed")],
                1)]));
    }

    [Fact]
    public void ALoopThatRepeats_IsGivenOnceWithItsCount()
    {
        // Arrange
        TimelineTransition[] log =
        [
            Entered("detected", T0),
            Entered("rebase_pending", T0.AddMinutes(1), cause: "before_ready"),
            Entered("checks_pending", T0.AddMinutes(2), cause: "before_ready"),
            Entered("rebase_pending", T0.AddMinutes(3), cause: "before_ready"),
            Entered("checks_pending", T0.AddMinutes(4), cause: "before_ready"),
        ];

        // Act
        IssueTimeline timeline = Compose(log);

        // Assert
        TimelineEntry.Steps folded = timeline.Rounds[0].Entries.OfType<TimelineEntry.Steps>().ShouldHaveSingleItem();
        folded.Loops.ShouldBe(
        [
            new TimelineStepLoop([new TimelineStep("detected", null)], 1),
            new TimelineStepLoop([new TimelineStep("rebase_pending", "before_ready"), new TimelineStep("checks_pending", "before_ready")], 2),
        ]);
    }

    [Fact]
    public void TheStepsTheIssueIsStillIn_HaveNoEnd()
    {
        // Arrange
        TimelineTransition[] log = [Entered("detected", T0), Entered("queued", T0.AddMinutes(1))];

        // Act
        IssueTimeline timeline = Compose(log);

        // Assert
        TimelineEntry.Steps folded = timeline.Rounds[0].Entries.OfType<TimelineEntry.Steps>().ShouldHaveSingleItem();
        (folded.EndedAt, folded.DurationMs).ShouldBe(((DateTimeOffset?)null, (long?)null));
    }

    [Fact]
    public void ARunBetweenCodeSteps_SplitsTheFold()
    {
        // Arrange
        TimelineTransition[] log =
        [
            Entered("detected", T0),
            Entered("review_queued", T0.AddMinutes(1)),
            Entered("review", T0.AddMinutes(3)),
        ];

        // Act
        // A carried-over review completes without entering review_in_progress.
        IssueTimeline timeline = Compose(log, [Run(WorkerRunId.New(), T0.AddMinutes(2), role: "review", carriedFrom: WorkerRunId.New())]);

        // Assert
        timeline.Rounds[0].Entries.Select(entry => entry.GetType()).ShouldBe(
            [typeof(TimelineEntry.Steps), typeof(TimelineEntry.Run), typeof(TimelineEntry.Steps)]);
    }

    [Fact]
    public void AFold_EndsAtARoundBoundary()
    {
        // Arrange
        TimelineTransition[] log =
        [
            Entered("detected", T0),
            Entered("checks_pending", T0.AddMinutes(1)),
            Entered("revision_queued", T0.AddMinutes(2), round: 2, cause: "failed_checks"),
        ];

        // Act
        IssueTimeline timeline = Compose(log);

        // Assert
        EntriesOf(timeline, 2).OfType<TimelineEntry.Steps>().ShouldHaveSingleItem().Loops.ShouldBe(
            [new TimelineStepLoop([new TimelineStep("revision_queued", "failed_checks")], 1)]);
    }

    [Fact]
    public void UnknownStateAndCauseTokens_PassThrough()
    {
        // Arrange
        TimelineTransition[] log = [Entered("detected", T0), Entered("newer_state", T0.AddMinutes(1), cause: "newer_cause")];

        // Act
        IssueTimeline timeline = Compose(log);

        // Assert
        timeline.Rounds[0].Entries.OfType<TimelineEntry.Steps>().ShouldHaveSingleItem().Loops.SelectMany(loop => loop.Steps)
            .ShouldContain(new TimelineStep("newer_state", "newer_cause"));
    }
}
