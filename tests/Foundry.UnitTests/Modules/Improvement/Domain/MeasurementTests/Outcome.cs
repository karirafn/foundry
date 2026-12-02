using Foundry.Modules.Improvement.Domain.Measurements;
using Foundry.Shared;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Improvement.Domain.MeasurementTests;

public sealed class Outcome
{
    private static readonly DateTimeOffset Start = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);

    private static MeasuredEntry Compare(
        decimal beforeValue,
        decimal? beforeDenominator,
        decimal afterValue,
        decimal? afterDenominator,
        MetricDirection direction = MetricDirection.LowerIsBetter) =>
        MeasuredEntry.Compare(
            "workers.failures.implement.timeout",
            "definition",
            new WindowFigure(beforeValue, beforeDenominator, direction),
            new WindowFigure(afterValue, afterDenominator, direction));

    private static MeasurementOutcome OutcomeOf(params MeasuredEntry[] entries) =>
        Measurement.Over(Start, Start.AddDays(30), entries).Outcome;

    [Fact]
    public void WhenTheRateFellAlthoughTheCountRose_ComparesRatesNotCounts()
    {
        // Arrange: 30 of 100 before is 30%; 20 of 50 after is 40%, a rise although the count fell.
        MeasuredEntry entry = Compare(30m, 100m, 20m, 50m);

        // Act & Assert
        OutcomeOf(entry).ShouldBe(MeasurementOutcome.NoImprovement);
    }

    [Fact]
    public void WhenTheAfterRateIsLowerForALowerIsBetterMetric_Helped()
    {
        // Act & Assert
        OutcomeOf(Compare(30m, 100m, 10m, 50m)).ShouldBe(MeasurementOutcome.Helped);
    }

    [Fact]
    public void WhenTheAfterRateIsHigherForAHigherIsBetterMetric_Helped()
    {
        // Act & Assert
        OutcomeOf(Compare(3m, 10m, 8m, 10m, MetricDirection.HigherIsBetter)).ShouldBe(MeasurementOutcome.Helped);
    }

    [Fact]
    public void WhenTheRatesAreEqual_NoImprovement()
    {
        // Act & Assert
        OutcomeOf(Compare(3m, 10m, 6m, 20m)).ShouldBe(MeasurementOutcome.NoImprovement);
    }

    [Fact]
    public void WhenOneDecidingEntryDidNotImprove_NoImprovement()
    {
        // Act & Assert
        OutcomeOf(Compare(30m, 100m, 10m, 50m), Compare(1m, 100m, 5m, 50m)).ShouldBe(MeasurementOutcome.NoImprovement);
    }

    [Fact]
    public void WhenTheAfterWindowCountedFewerThanTenInTheDenominator_TheEntryDoesNotDecide()
    {
        // Arrange
        MeasuredEntry entry = Compare(5m, 10m, 0m, 9m);

        // Act & Assert
        entry.Decides.ShouldBeFalse();
        OutcomeOf(entry).ShouldBe(MeasurementOutcome.InsufficientData);
    }

    [Fact]
    public void WhenAnEntryHasNoDenominator_ItIsShownButDoesNotDecide()
    {
        // Arrange
        MeasuredEntry entry = Compare(5m, null, 1m, null);

        // Act & Assert
        entry.ShouldSatisfyAllConditions(
            () => entry.Decides.ShouldBeFalse(),
            () => (entry.BeforeValue, entry.AfterValue).ShouldBe((5m, 1m)));
        OutcomeOf(entry).ShouldBe(MeasurementOutcome.InsufficientData);
    }

    [Fact]
    public void WhenAnEntryDeclaresNoDirection_ItDoesNotDecide()
    {
        // Act & Assert
        Compare(5m, 10m, 1m, 50m, MetricDirection.None).Decides.ShouldBeFalse();
    }

    [Fact]
    public void WhenOnlyANonDecidingEntryWorsened_TheDecidingOneDecides()
    {
        // Act & Assert
        OutcomeOf(Compare(30m, 100m, 10m, 50m), Compare(1m, 10m, 5m, 5m)).ShouldBe(MeasurementOutcome.Helped);
    }

    [Fact]
    public void WhenNoWindowStarted_InsufficientData()
    {
        // Act & Assert
        Measurement.WithoutWindow.Outcome.ShouldBe(MeasurementOutcome.InsufficientData);
    }

    [Theory]
    [InlineData("helped", "helped")]
    [InlineData("no_improvement", "no improvement")]
    [InlineData("insufficient_data", "insufficient data")]
    public void EachOutcomeTokenHasOneDisplay(string token, string display)
    {
        // Act
        MeasurementOutcome outcome = MeasurementOutcomeTokens.Table.FromToken(token).ShouldNotBeNull();

        // Assert
        (MeasurementOutcomeTokens.Table.ToToken(outcome), MeasurementOutcomeTokens.Display(outcome)).ShouldBe((token, display));
    }
}
