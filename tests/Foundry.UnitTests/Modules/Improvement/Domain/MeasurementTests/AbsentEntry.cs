using Foundry.Modules.Improvement.Domain.Measurements;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Shared;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Improvement.Domain.MeasurementTests;

public sealed class AbsentEntry
{
    private static MetricEntryId Id(string value) =>
        MetricEntryId.Create(value).ShouldBeOfType<Result<MetricEntryId>.Success>().Value;

    private static MetricEntry Entry(
        string id,
        decimal value,
        decimal denominator,
        MetricDirection direction = MetricDirection.LowerIsBetter) =>
        MetricEntry.Create(Id(id), "definition", value, denominator, [], null, direction: direction)
            .ShouldBeOfType<Result<MetricEntry>.Success>().Value;

    [Fact]
    public void WhenTheWindowHoldsTheEntry_ReturnsItsFigure()
    {
        // Act
        WindowFigure figure = WindowFigure.Of(Id("workers.failures.implement.timeout"), [Entry("workers.failures.implement.timeout", 2m, 8m)]);

        // Assert
        figure.ShouldBe(new WindowFigure(2m, 8m, MetricDirection.LowerIsBetter));
    }

    [Fact]
    public void WhenAGroupedRowIsAbsent_CountsZeroOverItsSiblingsDenominator()
    {
        // Act
        WindowFigure figure = WindowFigure.Of(
            Id("workers.failures.implement.timeout"),
            [Entry("workers.failures.implement.crash", 2m, 12m)]);

        // Assert
        figure.ShouldBe(new WindowFigure(0m, 12m, MetricDirection.LowerIsBetter));
    }

    [Fact]
    public void WhenAnAbsentRowHasNoSibling_CountsZeroOverZero()
    {
        // Act
        WindowFigure figure = WindowFigure.Of(Id("workers.failures.implement.timeout"), [Entry("workers.friction.other", 2m, 12m)]);

        // Assert
        (figure.Value, figure.Denominator, figure.Rate).ShouldBe((0m, 0m, null));
    }

    [Fact]
    public void WhenACitedIdIsRetired_ItsMeasurementReachesNoDecision()
    {
        // Arrange
        IReadOnlyList<MetricEntry> window =
        [
            Entry("issues.never_used.states.ever", 3m, 29m, MetricDirection.None),
            Entry("issues.never_used.states.window_beyond_ever", 1m, 29m, MetricDirection.None),
        ];
        MetricEntryId retired = Id("issues.never_used.states.window");

        // Act
        MeasuredEntry measured = MeasuredEntry.Compare(
            retired.Value,
            "definition",
            WindowFigure.Of(retired, window),
            WindowFigure.Of(retired, window));

        // Assert
        measured.Decides.ShouldBeFalse();
    }
}
