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
public sealed class PartialLogs
{
    [Fact]
    public void ALogNotStartingAtDetection_RecordsSinceItsFirstTransitionAndWithholdsBuckets()
    {
        // Arrange
        WorkerRunId before = WorkerRunId.New();
        TimelineTransition[] log = [Entered("review", T0), Entered("completed", T0.AddMinutes(10))];

        // Act
        IssueTimeline timeline = Compose(log, [Run(before, T0.AddHours(-2))]);

        // Assert
        timeline.ShouldSatisfyAllConditions(
            () => timeline.RecordedSince.ShouldBe(T0),
            () => timeline.TimeBuckets.ShouldBeNull(),
            () => IssueTimelineComposer.DowntimeWindow(log).ShouldBeNull());
    }

    [Fact]
    public void RunsBeforeThePartialLog_AreInALeadingUnrecordedRound()
    {
        // Arrange
        WorkerRunId before = WorkerRunId.New();
        TimelineTransition[] log = [Entered("review", T0), Entered("completed", T0.AddMinutes(10))];

        // Act
        IssueTimeline timeline = Compose(log, [Run(before, T0.AddHours(-2))]);

        // Assert
        TimelineRound leading = timeline.Rounds[^1];
        leading.ShouldSatisfyAllConditions(
            () => (leading.Unrecorded, leading.Number, leading.Current).ShouldBe((true, (int?)null, false)),
            () => (leading.StartedAt, leading.EndedAt).ShouldBe((T0.AddHours(-2), (DateTimeOffset?)T0)),
            () => leading.Entries.OfType<TimelineEntry.Run>().ShouldHaveSingleItem().WorkerRunId.ShouldBe(before.Value));
    }

    [Fact]
    public void AnIssueWithNoTransitions_HasItsRunsInOneUnrecordedRound()
    {
        // Arrange
        WorkerRunId run = WorkerRunId.New();

        // Act
        IssueTimeline timeline = Compose([], [Run(run, T0)]);

        // Assert
        timeline.ShouldSatisfyAllConditions(
            () => timeline.RecordedSince.ShouldBeNull(),
            () => timeline.TimeBuckets.ShouldBeNull(),
            () => timeline.Rounds.ShouldHaveSingleItem().ShouldSatisfyAllConditions(
                round => round.Unrecorded.ShouldBeTrue(),
                round => round.Current.ShouldBeTrue(),
                round => round.EndedAt.ShouldBeNull()));
    }

    [Fact]
    public void AnIssueWithNothingRecorded_HasNoRounds()
    {
        // Act
        IssueTimeline timeline = Compose([]);

        // Assert
        timeline.Rounds.ShouldBeEmpty();
    }
}
