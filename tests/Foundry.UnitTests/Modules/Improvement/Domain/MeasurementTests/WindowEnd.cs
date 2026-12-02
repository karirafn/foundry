using Foundry.Modules.Improvement.Domain.Measurements;
using Foundry.Shared;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Improvement.Domain.MeasurementTests;

public sealed class WindowEnd
{
    private static readonly DateTimeOffset Start = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);

    private static WindowFigure Figure(decimal denominator) => new(1m, denominator, MetricDirection.LowerIsBetter);

    [Fact]
    public void WhenEveryCandidateCountedForty_EndsNow()
    {
        // Arrange
        DateTimeOffset now = Start.AddDays(3);

        // Act & Assert
        Measurement.EndOf(Start, now, [Figure(40m), Figure(41m)]).ShouldBe(now);
    }

    [Fact]
    public void WhenACandidateCountedFewerThanForty_RunsOn()
    {
        // Act & Assert
        Measurement.EndOf(Start, Start.AddDays(3), [Figure(40m), Figure(39m)]).ShouldBeNull();
    }

    [Fact]
    public void WhenThirtyDaysPassedFirst_EndsThirtyDaysAfterTheStart()
    {
        // Act & Assert
        Measurement.EndOf(Start, Start.AddDays(31), [Figure(3m)]).ShouldBe(Start.AddDays(30));
    }

    [Fact]
    public void WhenNoCitedEntryIsACandidate_OnlyTheThirtyDayLimitEndsIt()
    {
        // Act & Assert
        (Measurement.EndOf(Start, Start.AddDays(29), []), Measurement.EndOf(Start, Start.AddDays(30), []))
            .ShouldBe((null, Start.AddDays(30)));
    }

    [Theory]
    [InlineData(MetricDirection.LowerIsBetter, 5, true)]
    [InlineData(MetricDirection.None, 5, false)]
    [InlineData(MetricDirection.LowerIsBetter, null, false)]
    public void ACandidateIsARateWithADeclaredDirection(MetricDirection direction, int? denominator, bool expected)
    {
        // Act & Assert
        Measurement.IsCandidate(new WindowFigure(1m, denominator, direction)).ShouldBe(expected);
    }
}
