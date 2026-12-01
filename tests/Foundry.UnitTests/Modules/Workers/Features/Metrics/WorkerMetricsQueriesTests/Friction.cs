using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.ValueObjects;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Metrics.WorkerMetricsQueriesTests;

public sealed class Friction : WorkerMetricsQueriesFixture
{
    [Fact]
    public async Task FrictionItemsAreCountedByCategoryOverTheRunsThatRecordedFriction()
    {
        // Arrange
        await CompleteAsync(
            Active(),
            T0,
            verdict: RunVerdict.Done([Item(FrictionCategory.MissingTool), Item(FrictionCategory.MissingTool), Item(FrictionCategory.UnclearSpec)]));
        await CompleteAsync(Active(WorkerRole.Triage), T0, verdict: RunVerdict.Done([Item(FrictionCategory.MissingTool)]));
        await CompleteAsync(Active(), T0, verdict: RunVerdict.Done([]));
        await CompleteAsync(Active(), T0, verdict: RunVerdict.Missing());

        // Act
        WorkerRunMetrics metrics = await MetricsAsync();

        // Assert
        string[] categories = ["missing_tool", "unclear_spec", "other"];
        categories.Select(category => Metric(metrics, WorkerMetricIds.Friction(category)))
            .Select(metric => (metric.Value, metric.Denominator, metric.UnknownCount, metric.RunIds.Count))
            .ShouldBe([(3m, 3, 1, 2), (1m, 3, 1, 1), (0m, 3, 1, 0)]);
    }

    private static FrictionItem Item(FrictionCategory category) => FrictionItem.TryCreate(category, "Had to guess.")!;
}
