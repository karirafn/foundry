using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Improvement.Features.MetricsPacketBuilderTests;

public sealed class Recompute : MetricsPacketBuilderFixture
{
    private static readonly DateTimeOffset From = Now.AddDays(-90);
    private static readonly DateTimeOffset To = Now.AddDays(-60);

    [Fact]
    public async Task WhenTheWindowProducesTheEntry_ReturnsItWithTheSameIdAndDefinitionOverThatWindow()
    {
        // Arrange
        WorkerMetricDefinition definition = WorkerMetricIds.Failures("review", "timeout");
        Workers.Metrics.Add(new WorkerMetric(definition, 4m, 9, []));

        // Act
        Result<MetricEntry> result = await RecomputeAsync(definition.Id, From, To);

        // Assert
        MetricEntry entry = result.ShouldBeOfType<Result<MetricEntry>.Success>().Value;
        (entry.Id.Value, entry.Definition, entry.Value, entry.Denominator).ShouldBe((definition.Id, definition.Definition, 4m, 9m));
        Workers.Windows.ShouldBe([(From, To)]);
    }

    [Fact]
    public async Task WhenTheEntryIsTheModulesOwn_RecomputesItOverThatWindow()
    {
        // Act
        Result<MetricEntry> result = await RecomputeAsync("improvement.cost_per_completed_issue", From, To);

        // Assert
        MetricEntry entry = result.ShouldBeOfType<Result<MetricEntry>.Success>().Value;
        entry.NoData.ShouldBeTrue();
    }

    [Fact]
    public async Task WhenTheWindowDoesNotProduceTheEntry_FailsWithUnknownMetricEntry()
    {
        // Act
        Result<MetricEntry> result = await RecomputeAsync("workers.failures.review.timeout", From, To);

        // Assert
        result.ShouldBeOfType<Result<MetricEntry>.Failure>().Error.Code.ShouldBe("Improvement.UnknownMetricEntry");
    }

    [Fact]
    public async Task WhenTheWindowEndsBeforeItStarts_FailsWithInvalidWindow()
    {
        // Act
        Result<MetricEntry> result = await RecomputeAsync("settings.never_used.at_default", To, From);

        // Assert
        result.ShouldBeOfType<Result<MetricEntry>.Failure>().Error.Code.ShouldBe("Improvement.InvalidWindow");
        Workers.Windows.ShouldBeEmpty();
    }
}
