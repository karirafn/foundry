using Foundry.Modules.Improvement.Domain.Packet;
using Foundry.Modules.Improvement.Domain.Snapshots;
using Foundry.Shared.Infrastructure.Outbox;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Improvement.Features.SnapshotTests;

public sealed class GapFill : SnapshotFixture
{
    [Fact]
    public async Task AtStartupTheFirstTickStoresEveryFinishedDayAndWeekSinceTheEarliestSource()
    {
        // Arrange
        Issues.FirstTransitionAt = LastWeek.AddHours(13);

        // Act
        await Service().TickForTest(Ct);

        // Assert
        List<MetricSnapshot> stored = await SnapshotsAsync();
        Buckets(stored, BucketKind.Day).ShouldBe([.. Enumerable.Range(0, 9).Select(i => LastWeek.AddDays(i))]);
        Buckets(stored, BucketKind.Week).ShouldBe([LastWeek]);
    }

    [Fact]
    public async Task TheBackfillStartsAtTheEarlierOfTheFirstTransitionAndTheFirstRun()
    {
        // Arrange
        Issues.FirstTransitionAt = LastWeek.AddDays(5);
        Workers.FirstRunCreatedAt = LastWeek.AddDays(-1).AddHours(3);

        // Act
        await Service().TickForTest(Ct);

        // Assert
        List<MetricSnapshot> stored = await SnapshotsAsync();
        Buckets(stored, BucketKind.Day)[0].ShouldBe(LastWeek.AddDays(-1));
        Buckets(stored, BucketKind.Week).ShouldBe([LastWeek.AddDays(-7), LastWeek]);
    }

    [Fact]
    public async Task WithNoSourceRowNothingIsBackfilled()
    {
        // Act
        await Service().TickForTest(Ct);

        // Assert
        (await SnapshotsAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task EachMissingBucketIsComputedOnceOverItsOwnWindowOldestFirst()
    {
        // Arrange
        Workers.FirstRunCreatedAt = Wednesday.AddDays(-2);

        // Act
        await Service().TickForTest(Ct);

        // Assert: Monday and Tuesday, then the hour the observation reads.
        Workers.Windows.ShouldBe(
        [
            (LastWeek.AddDays(7), LastWeek.AddDays(8)),
            (LastWeek.AddDays(8), LastWeek.AddDays(9)),
            (Wednesday.AddHours(-1), Wednesday),
        ]);
    }

    [Fact]
    public async Task ABucketThatEndedWhileFoundryWasOffIsFilledAtTheNextStartupAndStoredBucketsAreNotRecomputed()
    {
        // Arrange
        Workers.FirstRunCreatedAt = Wednesday.AddDays(-1);
        await Service().TickForTest(Ct);
        Workers.Windows.Clear();
        Clock.Now = Wednesday.AddDays(3);

        // Act: a new process, so a new service with no throttle state.
        await Service().TickForTest(Ct);

        // Assert
        Workers.Windows.Take(3).ShouldBe(
        [
            (LastWeek.AddDays(9), LastWeek.AddDays(10)),
            (LastWeek.AddDays(10), LastWeek.AddDays(11)),
            (LastWeek.AddDays(11), LastWeek.AddDays(12)),
        ]);
    }

    [Fact]
    public async Task WithinTheHourASecondTickFillsNothing()
    {
        // Arrange
        Workers.FirstRunCreatedAt = Wednesday.AddDays(-1);
        Foundry.Modules.Improvement.Features.Snapshots.MetricSnapshotService service = Service();
        await service.TickForTest(Ct);
        Workers.Windows.Clear();
        Clock.Now = Wednesday.AddMinutes(59);

        // Act
        await service.TickForTest(Ct);

        // Assert
        Workers.Windows.ShouldBeEmpty();
    }

    [Fact]
    public async Task AFinishedBucketWithNoActivityStoresEveryEntryAsNoData()
    {
        // Arrange
        Workers.FirstRunCreatedAt = Wednesday.AddDays(-1);

        // Act
        await Service().TickForTest(Ct);

        // Assert
        List<MetricSnapshot> stored = await SnapshotsAsync();
        stored.ShouldNotBeEmpty();
        stored.Where(s => !s.NoData).Select(s => s.EntryId).ShouldBeEmpty();
    }

    [Fact]
    public async Task APointInTimeEntryOfABackfilledBucketIsNoDataNotItsValueAtFillTime()
    {
        // Arrange
        Workers.FirstRunCreatedAt = Wednesday.AddDays(-1);
        DeadLetters.Counts.Add(new OutboxDeadLetterCount("Some.Event", 3));

        // Act
        await Service().TickForTest(Ct);

        // Assert
        MetricSnapshot deadLetters = (await SnapshotsAsync()).Single(s => s.EntryId == ImprovementMetricIds.OutboxDeadLetters.Id);
        (deadLetters.Value, deadLetters.NoData).ShouldBe((null, true));
    }

    [Fact]
    public async Task APointInTimeEntryStoresItsLatestObservationFromInsideTheBucket()
    {
        // Arrange
        Workers.FirstRunCreatedAt = Wednesday.AddDays(-1);
        DateTimeOffset tuesday = Wednesday.AddDays(-1);
        Clock.Now = tuesday.AddHours(-2);
        DeadLetters.Counts.Add(new OutboxDeadLetterCount("Some.Event", 2));
        await Service().TickForTest(Ct);
        Clock.Now = tuesday;
        DeadLetters.Counts[0] = new OutboxDeadLetterCount("Some.Event", 3);
        await Service().TickForTest(Ct);
        DeadLetters.Counts[0] = new OutboxDeadLetterCount("Some.Event", 9);
        Clock.Now = Wednesday;

        // Act
        await Service().TickForTest(Ct);

        // Assert
        MetricSnapshot deadLetters = (await SnapshotsAsync())
            .Single(s => s.EntryId == ImprovementMetricIds.OutboxDeadLetters.Id && s.BucketKind == BucketKind.Day);
        (deadLetters.BucketStart, deadLetters.Value, deadLetters.NoData).ShouldBe((LastWeek.AddDays(8), 3m, false));
    }

    [Fact]
    public async Task AnObservedKeyTheSourceNoLongerReportsIsStillStoredForItsBucket()
    {
        // Arrange
        Workers.FirstRunCreatedAt = Wednesday.AddDays(-1);
        Clock.Now = Wednesday.AddDays(-1);
        DeadLetters.Counts.Add(new OutboxDeadLetterCount("Some.Event", 2));
        await Service().TickForTest(Ct);
        DeadLetters.Counts.Clear();
        Clock.Now = Wednesday;

        // Act
        await Service().TickForTest(Ct);

        // Assert
        MetricSnapshot byType = (await SnapshotsAsync())
            .Single(s => s.EntryId == ImprovementMetricIds.OutboxDeadLettersByType("Event").Id);
        (byType.Key, byType.Value).ShouldBe(("Event", 2m));
    }

    [Fact]
    public async Task AfterTheFillOnlyObservationsFromTheOpenWeekAreKept()
    {
        // Arrange
        Clock.Now = LastWeek.AddDays(6);
        await Service().TickForTest(Ct);
        Workers.FirstRunCreatedAt = LastWeek;
        Clock.Now = Wednesday;

        // Act
        await Service().TickForTest(Ct);

        // Assert
        List<MetricObservation> kept = await ObservationsAsync();
        kept.ShouldNotBeEmpty();
        kept.ShouldAllBe(o => o.ObservedAt == Wednesday);
    }

    private static List<DateTimeOffset> Buckets(IEnumerable<MetricSnapshot> stored, BucketKind kind) =>
        [.. stored.Where(s => s.BucketKind == kind).Select(s => s.BucketStart).Distinct().Order()];
}
