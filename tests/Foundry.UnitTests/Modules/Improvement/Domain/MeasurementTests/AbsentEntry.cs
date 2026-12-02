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

    private static MetricEntry Entry(string id, decimal value, decimal denominator) =>
        MetricEntry.Create(Id(id), "definition", value, denominator, [], null, direction: MetricDirection.LowerIsBetter)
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
}
