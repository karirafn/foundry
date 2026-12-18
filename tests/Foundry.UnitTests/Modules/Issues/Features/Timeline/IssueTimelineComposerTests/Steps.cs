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
        TimelineEntry.Steps[] steps = [.. timeline.Rounds[0].Entries.OfType<TimelineEntry.Steps>().TakeLast(2)];
        steps.ShouldBe(
        [
            new TimelineEntry.Steps(
                T0.AddMinutes(10),
                T0.AddMinutes(20),
                10 * 60_000,
                "foundry_code",
                [new TimelineStepLoop([new TimelineStep("rebase_pending", "after_run"), new TimelineStep("checks_pending", "after_run")], 1)]),
            new TimelineEntry.Steps(
                T0.AddMinutes(20),
                T0.AddMinutes(25),
                5 * 60_000,
                "waiting",
                [new TimelineStepLoop([new TimelineStep("review_queued", "passed")], 1)]),
        ]);
    }

    [Fact]
    public void AMixedFold_SplitsIntoWaitingFoundryCodeAndYouEntries()
    {
        // Arrange
        TimelineTransition[] log =
        [
            Entered("detected", T0),
            Entered("review_queued", T0.AddMinutes(1)),
            Entered("rebase_pending", T0.AddMinutes(3)),
            Entered("checks_pending", T0.AddMinutes(4)),
            Entered("review", T0.AddMinutes(6)),
        ];

        // Act
        IssueTimeline timeline = Compose(log);

        // Assert
        timeline.Rounds[0].Entries.OfType<TimelineEntry.Steps>()
            .Select(steps => (steps.Bucket, steps.StartedAt, steps.EndedAt, steps.DurationMs))
            .ShouldBe(
            [
                ("foundry_code", T0, (DateTimeOffset?)T0.AddMinutes(1), (long?)60_000),
                ("waiting", T0.AddMinutes(1), T0.AddMinutes(3), 120_000),
                ("foundry_code", T0.AddMinutes(3), T0.AddMinutes(6), 180_000),
                ("you", T0.AddMinutes(6), null, null),
            ]);
    }

    [Fact]
    public void AnUnknownToken_HasNoBucketAndNeverFoldsWithAKnownNeighbour()
    {
        // Arrange
        TimelineTransition[] log =
        [
            Entered("detected", T0),
            Entered("newer_state", T0.AddMinutes(1)),
            Entered("newer_state", T0.AddMinutes(2)),
            Entered("checks_pending", T0.AddMinutes(3)),
        ];

        // Act
        IssueTimeline timeline = Compose(log);

        // Assert
        timeline.Rounds[0].Entries.OfType<TimelineEntry.Steps>().Select(steps => steps.Bucket)
            .ShouldBe(["foundry_code", null, "foundry_code"]);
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
        folded.Bucket.ShouldBe("foundry_code");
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
        TimelineEntry.Steps[] all = [.. timeline.Rounds[0].Entries.OfType<TimelineEntry.Steps>()];
        all.Length.ShouldBe(2);
        all[0].EndedAt.ShouldBe(T0.AddMinutes(1));
        TimelineEntry.Steps folded = all[1];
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
            [typeof(TimelineEntry.Steps), typeof(TimelineEntry.Steps), typeof(TimelineEntry.Run), typeof(TimelineEntry.Steps)]);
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
        TimelineEntry.Steps unknown = timeline.Rounds[0].Entries.OfType<TimelineEntry.Steps>()
            .Single(steps => steps.Loops.SelectMany(loop => loop.Steps).Contains(new TimelineStep("newer_state", "newer_cause")));
        unknown.Bucket.ShouldBeNull();
    }
}
