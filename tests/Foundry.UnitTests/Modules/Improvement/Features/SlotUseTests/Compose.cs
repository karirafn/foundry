using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Improvement.Features.Packet.Flow;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Improvement.Features.SlotUseTests;

public sealed class Compose
{
    private static readonly DateTimeOffset From = new(2026, 12, 9, 8, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset To = From.AddHours(10);

    private readonly List<SlotSpan> _spans = [];
    private readonly List<DowntimeInterval> _downtime = [];
    private DateTimeOffset _sessionsRecordedSince = From.AddDays(-10);
    private int _missingExit;

    [Fact]
    public void SlotHoursHeldAreSetAgainstTheSlotsAvailableWhileRunning()
    {
        // Arrange
        SlotSpan span = Span(From.AddHours(1), From.AddHours(3));
        Span(From.AddHours(2), From.AddHours(6));

        // Act
        MetricEntry entry = Run(maxConcurrent: 2);

        // Assert
        (entry.Value, entry.Denominator, entry.NoData).ShouldBe((6m, 20m, false));
        entry.RunIds.ShouldContain(span.RunId);
    }

    [Fact]
    public void DowntimeIsLeftOutOfBothTheHeldAndTheRunningHours()
    {
        // Arrange
        Span(From.AddHours(1), From.AddHours(5));
        _downtime.Add(new DowntimeInterval(From.AddHours(4), From.AddHours(8)));

        // Act
        MetricEntry entry = Run(maxConcurrent: 1);

        // Assert
        (entry.Value, entry.Denominator).ShouldBe((3m, 6m));
    }

    [Fact]
    public void ASpanReachingOutsideTheWindowCountsOnlyItsOverlap()
    {
        // Arrange
        Span(From.AddHours(-3), From.AddHours(1));
        Span(To.AddHours(-1), To.AddHours(2));

        // Act
        MetricEntry entry = Run(maxConcurrent: 1);

        // Assert
        entry.Value.ShouldBe(2m);
    }

    [Fact]
    public void RunsWithNoContainerStopAreUnknown()
    {
        // Arrange
        _missingExit = 2;

        // Act
        MetricEntry entry = Run(maxConcurrent: 1);

        // Assert
        entry.UnknownCount.ShouldBe(2);
    }

    [Fact]
    public void OnlyTimeAfterContainerStopsWereRecordedIsMeasured()
    {
        // Arrange
        DateTimeOffset since = WorkerMetricIds.ContainerTimesRecordedSince;

        // Act
        MetricEntry entry = SlotUseComposer.Compose(
            since.AddHours(-4),
            since.AddHours(2),
            new SlotSpanHistory(_spans, 0),
            new DowntimeHistory(_sessionsRecordedSince, _downtime),
            maxConcurrent: 1);

        // Assert
        entry.Denominator.ShouldBe(2m);
    }

    [Fact]
    public void AWindowEndingBeforeContainerStopsWereRecordedHasNoData()
    {
        // Arrange
        DateTimeOffset since = WorkerMetricIds.ContainerTimesRecordedSince;

        // Act
        MetricEntry entry = SlotUseComposer.Compose(
            since.AddDays(-1),
            since,
            new SlotSpanHistory(_spans, 0),
            new DowntimeHistory(_sessionsRecordedSince, _downtime),
            maxConcurrent: 1);

        // Assert
        (entry.Value, entry.NoData).ShouldBe((null, true));
    }

    [Fact]
    public void AWindowEndingBeforeTheFirstHostSessionHasNoData()
    {
        // Arrange
        _sessionsRecordedSince = To;

        // Act
        MetricEntry entry = Run(maxConcurrent: 1);

        // Assert
        entry.NoData.ShouldBeTrue();
    }

    [Fact]
    public void AWindowEntirelyInDowntimeHasNoData()
    {
        // Arrange
        _downtime.Add(new DowntimeInterval(From, To));

        // Act
        MetricEntry entry = Run(maxConcurrent: 1);

        // Assert
        (entry.Value, entry.NoData).ShouldBe((null, true));
    }

    private MetricEntry Run(int maxConcurrent) =>
        SlotUseComposer.Compose(
            From,
            To,
            new SlotSpanHistory(_spans, _missingExit),
            new DowntimeHistory(_sessionsRecordedSince, _downtime),
            maxConcurrent);

    private SlotSpan Span(DateTimeOffset createdAt, DateTimeOffset exitedAt)
    {
        SlotSpan span = new(Guid.NewGuid(), createdAt, exitedAt);
        _spans.Add(span);
        return span;
    }
}
