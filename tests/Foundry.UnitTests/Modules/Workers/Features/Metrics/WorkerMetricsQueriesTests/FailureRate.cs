using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Metrics.WorkerMetricsQueriesTests;

public sealed class FailureRate : WorkerMetricsQueriesFixture
{
    [Fact]
    public async Task FailedRunsOfEveryRoleAreCountedOverTheRunsThatCompletedOrFailed()
    {
        // Arrange
        FailedRun implement = await FailAsync(Active(), T0);
        FailedRun triage = await FailAsync(Active(WorkerRole.Triage), T0.AddHours(1));
        await CompleteAsync(Active(WorkerRole.Review), T0);

        // Act
        WorkerRunMetrics metrics = await MetricsAsync();

        // Assert
        WorkerMetric metric = Metric(metrics, WorkerMetricIds.FailureRate);
        metric.ShouldSatisfyAllConditions(
            () => metric.Value.ShouldBe(2m),
            () => metric.Denominator.ShouldBe(3),
            () => metric.RunIds.ShouldBe([triage.Id, implement.Id]),
            () => metric.Direction.ShouldBe(Foundry.Shared.MetricDirection.LowerIsBetter));
    }

    [Fact]
    public async Task WithNoRunInTheWindowTheDenominatorIsZero()
    {
        // Act
        WorkerRunMetrics metrics = await MetricsAsync();

        // Assert
        Metric(metrics, WorkerMetricIds.FailureRate).Denominator.ShouldBe(0);
    }
}
