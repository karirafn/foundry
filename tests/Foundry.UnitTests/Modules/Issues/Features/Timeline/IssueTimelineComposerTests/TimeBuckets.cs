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
public sealed class TimeBuckets
{
    private static readonly TimelineTransition[] Log =
    [
        Entered("detected", T0),
        Entered("queued", T0.AddMinutes(1)),
        Entered("in_progress", T0.AddMinutes(11)),
        Entered("review", T0.AddMinutes(41)),
        Entered("completed", T0.AddMinutes(101), actor: TransitionActor.Person),
    ];

    [Fact]
    public void EachIntervalCountsTowardItsStatesBucket()
    {
        // Act
        IssueTimeline timeline = Compose(Log);

        // Assert
        timeline.TimeBuckets.ShouldBe(new TimelineTimeBuckets(
            ClaudeWorking: 30 * 60_000,
            FoundryCode: 1 * 60_000,
            Waiting: 10 * 60_000,
            You: 60 * 60_000,
            DowntimeExcludedMs: 0));
    }

    [Fact]
    public void DowntimeIsSubtractedFromEveryIntervalItOverlaps()
    {
        // Arrange
        // Down from inside the queue wait until inside the run: 5 minutes of each.
        DowntimeHistory downtime = new(T0.AddDays(-1), [new DowntimeInterval(T0.AddMinutes(6), T0.AddMinutes(16))]);

        // Act
        IssueTimeline timeline = Compose(Log, downtime: downtime);

        // Assert
        timeline.TimeBuckets.ShouldBe(new TimelineTimeBuckets(
            ClaudeWorking: 25 * 60_000,
            FoundryCode: 1 * 60_000,
            Waiting: 5 * 60_000,
            You: 60 * 60_000,
            DowntimeExcludedMs: 10 * 60_000));
    }

    [Fact]
    public void DowntimeBeforeSessionsWereRecorded_SubtractsNothing()
    {
        // Arrange
        DowntimeHistory downtime = new(T0.AddMinutes(16), [new DowntimeInterval(T0.AddMinutes(6), T0.AddMinutes(16))]);

        // Act
        IssueTimeline timeline = Compose(Log, downtime: downtime);

        // Assert
        timeline.TimeBuckets.ShouldNotBeNull().DowntimeExcludedMs.ShouldBe(0);
    }

    [Fact]
    public void AnUnknownStatesInterval_CountsTowardNoBucket()
    {
        // Arrange
        TimelineTransition[] log = [Entered("detected", T0), Entered("newer_state", T0.AddMinutes(1)), Entered("queued", T0.AddMinutes(5))];

        // Act
        IssueTimeline timeline = Compose(log);

        // Assert
        timeline.TimeBuckets.ShouldBe(new TimelineTimeBuckets(0, 60_000, 0, 0, 0));
    }

    [Fact]
    public void TheDowntimeWindow_SpansTheLog()
    {
        // Act
        (DateTimeOffset From, DateTimeOffset To)? window = IssueTimelineComposer.DowntimeWindow(Log);

        // Assert
        window.ShouldBe((T0, T0.AddMinutes(101)));
    }

    [Fact]
    public void ALogOfOneInstant_HasNoDowntimeWindow()
    {
        // Act
        (DateTimeOffset From, DateTimeOffset To)? window = IssueTimelineComposer.DowntimeWindow([Entered("detected", T0), Entered("queued", T0)]);

        // Assert
        window.ShouldBeNull();
    }
}
