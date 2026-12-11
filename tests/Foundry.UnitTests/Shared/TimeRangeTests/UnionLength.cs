using Foundry.Shared;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Shared.TimeRangeTests;

public sealed class UnionLength
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 10, 8, 0, 0, TimeSpan.Zero);

    private static TimeRange Hours(int start, int end) => new(T0.AddHours(start), T0.AddHours(end));

    [Fact]
    public void OverlappingRangesCountTheirSharedTimeOnce()
    {
        // Act
        TimeSpan length = TimeRange.UnionLength([Hours(0, 3), Hours(2, 5)], Hours(0, 10));

        // Assert
        length.ShouldBe(TimeSpan.FromHours(5));
    }

    [Fact]
    public void DisjointRangesAddUp()
    {
        // Act
        TimeSpan length = TimeRange.UnionLength([Hours(6, 7), Hours(0, 1)], Hours(0, 10));

        // Assert
        length.ShouldBe(TimeSpan.FromHours(2));
    }

    [Fact]
    public void RangesAreClippedToTheBounds()
    {
        // Act
        TimeSpan length = TimeRange.UnionLength([Hours(0, 4), Hours(8, 20), Hours(30, 40)], Hours(2, 10));

        // Assert
        length.ShouldBe(TimeSpan.FromHours(4));
    }

    [Fact]
    public void NoRangeIsZero()
    {
        // Act
        TimeSpan length = TimeRange.UnionLength([], Hours(0, 10));

        // Assert
        length.ShouldBe(TimeSpan.Zero);
    }

    [Fact]
    public void ARangeEndingBeforeItStartsIsRejected()
    {
        // Act & Assert
        Should.Throw<ArgumentException>(() => new TimeRange(T0, T0.AddTicks(-1)));
    }
}
