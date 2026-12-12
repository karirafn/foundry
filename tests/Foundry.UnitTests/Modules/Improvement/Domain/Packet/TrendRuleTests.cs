using Foundry.Modules.Improvement.Domain.Packet;
using Foundry.Shared;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Improvement.Domain.Packet;

public sealed class TrendRuleTests
{
    private static readonly decimal[] EightEqualWeeks = [100m, 100m, 100m, 100m, 100m, 100m, 100m, 100m];

    [Fact]
    public void EightEqualWeeksAndA1PercentChangeIsSteady()
    {
        // Act
        MetricTrend? trend = TrendRule.Of(EightEqualWeeks, 101m, denominator: null, MetricDirection.LowerIsBetter);

        // Assert
        trend.ShouldBe(new MetricTrend(100m, 101m, TrendMark.Steady));
    }

    [Fact]
    public void EightEqualWeeksAndA15PercentWorseChangeIsWorse()
    {
        // Act
        MetricTrend? trend = TrendRule.Of(EightEqualWeeks, 115m, denominator: null, MetricDirection.LowerIsBetter);

        // Assert
        trend.ShouldBe(new MetricTrend(100m, 115m, TrendMark.Worse));
    }

    [Fact]
    public void AMedianOf0AndAValueOf1OnALowerIsBetterFigureIsWorse()
    {
        // Act
        MetricTrend? trend = TrendRule.Of([0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m], 1m, denominator: null, MetricDirection.LowerIsBetter);

        // Assert
        trend.ShouldBe(new MetricTrend(0m, 1m, TrendMark.Worse));
    }

    [Fact]
    public void AShareOver2SamplesHasNoTrend()
    {
        // Act
        MetricTrend? trend = TrendRule.Of([0.5m, 0.5m, 0.5m, 0.5m], 1m, denominator: 2m, MetricDirection.LowerIsBetter);

        // Assert
        trend.ShouldBeNull();
    }

    [Fact]
    public void AShareOver5SamplesHasATrend()
    {
        // Act
        MetricTrend? trend = TrendRule.Of([0.5m, 0.5m, 0.5m, 0.5m], 1m, denominator: 5m, MetricDirection.LowerIsBetter);

        // Assert
        trend.ShouldBe(new MetricTrend(0.5m, 1m, TrendMark.Worse));
    }

    [Fact]
    public void ALowerIsBetterFigureThatImproves30PercentIsBetter()
    {
        // Act
        MetricTrend? trend = TrendRule.Of(EightEqualWeeks, 70m, denominator: null, MetricDirection.LowerIsBetter);

        // Assert
        trend.ShouldBe(new MetricTrend(100m, 70m, TrendMark.Better));
    }

    [Fact]
    public void AHigherIsBetterFigureThatFalls15PercentIsWorse()
    {
        // Act
        MetricTrend? trend = TrendRule.Of(EightEqualWeeks, 85m, denominator: null, MetricDirection.HigherIsBetter);

        // Assert
        trend.ShouldBe(new MetricTrend(100m, 85m, TrendMark.Worse));
    }

    [Fact]
    public void ANoisySeriesWithAMadOf12PercentAndA20PercentWorseValueIsSteady()
    {
        // Arrange: median 100, absolute deviations 12, 12, 12, 0, 0, 12, 12, 12, so the MAD is 12.
        decimal[] noisy = [88m, 88m, 88m, 100m, 100m, 112m, 112m, 112m];

        // Act
        MetricTrend? trend = TrendRule.Of(noisy, 120m, denominator: null, MetricDirection.LowerIsBetter);

        // Assert
        trend.ShouldBe(new MetricTrend(100m, 120m, TrendMark.Steady));
    }

    [Fact]
    public void AnEvenBaselineTakesTheMeanOfItsTwoMiddleValuesAsMedian()
    {
        // Act
        MetricTrend? trend = TrendRule.Of([10m, 20m, 30m, 40m], 25m, denominator: null, MetricDirection.LowerIsBetter);

        // Assert
        trend.ShouldNotBeNull().Median.ShouldBe(25m);
    }

    [Fact]
    public void AChangeOfExactlyTheThresholdIsSteady()
    {
        // Act
        MetricTrend? trend = TrendRule.Of(EightEqualWeeks, 110m, denominator: null, MetricDirection.LowerIsBetter);

        // Assert
        trend.ShouldNotBeNull().Mark.ShouldBe(TrendMark.Steady);
    }

    [Fact]
    public void FewerThan4EarlierWeeksGiveNoTrend()
    {
        // Act
        MetricTrend? trend = TrendRule.Of([100m, 100m, 100m], 200m, denominator: null, MetricDirection.LowerIsBetter);

        // Assert
        trend.ShouldBeNull();
    }

    [Fact]
    public void AFigureWithNoDirectionHasNoTrend()
    {
        // Act
        MetricTrend? trend = TrendRule.Of(EightEqualWeeks, 200m, denominator: null, MetricDirection.None);

        // Assert
        trend.ShouldBeNull();
    }
}
