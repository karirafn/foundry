using System.Globalization;

using Foundry.Modules.Improvement.Domain.Snapshots;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Improvement.Domain.Snapshots;

public sealed class SnapshotBucketTests
{
    [Theory]
    [InlineData("2026-11-30T00:00:00Z", "2026-11-30T00:00:00Z")]
    [InlineData("2026-12-02T10:00:00Z", "2026-11-30T00:00:00Z")]
    [InlineData("2026-12-06T23:59:59Z", "2026-11-30T00:00:00Z")]
    [InlineData("2026-12-07T00:00:00Z", "2026-12-07T00:00:00Z")]
    public void AWeekRunsFromMonday0000UtcToTheNextMonday(string instant, string weekStart)
    {
        // Act
        SnapshotBucket week = SnapshotBucket.Containing(BucketKind.Week, DateTimeOffset.Parse(instant, CultureInfo.InvariantCulture));

        // Assert
        (week.Start, week.End).ShouldBe((DateTimeOffset.Parse(weekStart, CultureInfo.InvariantCulture), DateTimeOffset.Parse(weekStart, CultureInfo.InvariantCulture).AddDays(7)));
    }

    [Fact]
    public void ADayIsTheUtcDayHoldingTheInstantWhateverItsOffset()
    {
        // Act
        SnapshotBucket day = SnapshotBucket.Containing(BucketKind.Day, new DateTimeOffset(2026, 12, 2, 1, 0, 0, TimeSpan.FromHours(3)));

        // Assert
        (day.Start, day.End).ShouldBe((DateTimeOffset.Parse("2026-12-01T00:00:00Z", CultureInfo.InvariantCulture), DateTimeOffset.Parse("2026-12-02T00:00:00Z", CultureInfo.InvariantCulture)));
    }

    [Fact]
    public void TheOpenBucketIsNotFinished()
    {
        // Act
        List<SnapshotBucket> finished =
        [
            .. SnapshotBucket.FinishedSince(BucketKind.Day, DateTimeOffset.Parse("2026-12-01T12:00:00Z", CultureInfo.InvariantCulture), DateTimeOffset.Parse("2026-12-03T00:00:00Z", CultureInfo.InvariantCulture)),
        ];

        // Assert
        finished.Select(b => b.Start).ShouldBe([DateTimeOffset.Parse("2026-12-01T00:00:00Z", CultureInfo.InvariantCulture), DateTimeOffset.Parse("2026-12-02T00:00:00Z", CultureInfo.InvariantCulture)]);
    }
}
