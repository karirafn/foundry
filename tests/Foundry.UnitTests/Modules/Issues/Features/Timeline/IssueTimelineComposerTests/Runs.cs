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

public sealed class Runs
{
    [Fact]
    public void ARun_IsPlacedInTheRoundOfTheTransitionNamingIt()
    {
        // Arrange
        WorkerRunId runId = WorkerRunId.New();
        TimelineTransition[] log =
        [
            Entered("detected", T0),
            Entered("revision_queued", T0.AddMinutes(10), round: 2, cause: "failed_checks"),
            Entered("revision_in_progress", T0.AddMinutes(20), round: 2, runId: runId),
        ];

        // Act
        // Created before round 2 began, so only the transition can place it there.
        IssueTimeline timeline = Compose(log, [Run(runId, T0.AddMinutes(5))]);

        // Assert
        EntriesOf(timeline, 2).OfType<TimelineEntry.Run>().ShouldHaveSingleItem().WorkerRunId.ShouldBe(runId.Value);
        EntriesOf(timeline, 1).OfType<TimelineEntry.Run>().ShouldBeEmpty();
    }

    [Fact]
    public void ARunNoTransitionNames_IsPlacedByWhenItWasCreated()
    {
        // Arrange
        WorkerRunId runId = WorkerRunId.New();
        TimelineTransition[] log =
        [
            Entered("detected", T0),
            Entered("revision_queued", T0.AddMinutes(10), round: 2, cause: "failed_checks"),
        ];

        // Act
        IssueTimeline timeline = Compose(log, [Run(runId, T0.AddMinutes(5), role: "postmortem")]);

        // Assert
        EntriesOf(timeline, 1).OfType<TimelineEntry.Run>().ShouldHaveSingleItem().Role.ShouldBe("postmortem");
    }

    [Fact]
    public void ARun_CarriesItsSummaryFields()
    {
        // Arrange
        WorkerRunId runId = WorkerRunId.New();
        IssueRunSummary summary = new(
            runId, "implement", "feature", "failed", T0, T0.AddMinutes(1), T0.AddMinutes(9), 480_000, 0.75m, 1200, 300,
            "claude-opus-5-5", "high", "timed_out", HasStoredLog: true);

        // Act
        IssueTimeline timeline = Compose([Entered("detected", T0.AddMinutes(-1))], [summary]);

        // Assert
        timeline.Rounds.ShouldHaveSingleItem().Entries.OfType<TimelineEntry.Run>().ShouldHaveSingleItem().ShouldBe(new TimelineEntry.Run(
            runId.Value, "implement", "feature", "failed", T0, T0.AddMinutes(1), T0.AddMinutes(9), 480_000, 0.75m, 1200, 300,
            "claude-opus-5-5", "high", "timed_out", HasStoredLog: true, CarriedOver: false, CarriedFromRunId: null, Decisions: []));
    }

    [Fact]
    public void ACarriedOverReview_IsFlaggedWithItsSourceRun()
    {
        // Arrange
        WorkerRunId source = WorkerRunId.New();
        WorkerRunId carried = WorkerRunId.New();

        // Act
        IssueTimeline timeline = Compose(
            [Entered("detected", T0)],
            [Run(source, T0.AddMinutes(1), role: "review"), Run(carried, T0.AddMinutes(2), role: "review", carriedFrom: source)]);

        // Assert
        timeline.Rounds[0].Entries.OfType<TimelineEntry.Run>().Select(run => (run.CarriedOver, run.CarriedFromRunId)).ShouldBe(
            [(false, (Guid?)null), (true, source.Value)]);
    }

    [Fact]
    public void ARunStillRunning_IsTheCurrentRoundsLastRun()
    {
        // Arrange
        WorkerRunId done = WorkerRunId.New();
        WorkerRunId running = WorkerRunId.New();
        TimelineTransition[] log =
        [
            Entered("detected", T0),
            Entered("revision_queued", T0.AddMinutes(1), round: 2, cause: "review_findings"),
            Entered("revision_in_progress", T0.AddMinutes(2), round: 2, runId: running),
        ];

        // Act
        IssueTimeline timeline = Compose(log, [Run(done, T0.AddMinutes(0.5)), Run(running, T0.AddMinutes(2), state: "running")]);

        // Assert
        TimelineRound current = timeline.Rounds.Single(round => round.Current);
        TimelineEntry.Run last = current.Entries.OfType<TimelineEntry.Run>().Last();
        (last.WorkerRunId, last.EndedAt).ShouldBe((running.Value, (DateTimeOffset?)null));
    }
}
