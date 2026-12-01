using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Metrics.WorkerMetricsQueriesTests;

public sealed class Failures : WorkerMetricsQueriesFixture
{
    [Fact]
    public async Task FailedRunsAreCountedByRoleAndCategoryOverTheRolesRunsNewestFirst()
    {
        // Arrange
        FailedRun older = await FailAsync(Active(), T0);
        FailedRun newer = await FailAsync(Active(), T0.AddHours(1));
        await FailAsync(Active(), T0, new FailureReason.TimedOut());
        await CompleteAsync(Active(), T0);
        await FailAsync(Active(WorkerRole.Triage), T0);

        // Act
        WorkerRunMetrics metrics = await MetricsAsync();

        // Assert
        WorkerMetric metric = Metric(metrics, WorkerMetricIds.Failures("implement", FailureCategory.NonZeroExitToken));
        metric.ShouldSatisfyAllConditions(
            () => metric.Value.ShouldBe(2m),
            () => metric.Denominator.ShouldBe(4),
            () => metric.RunIds.ShouldBe([newer.Id, older.Id]));
    }

    [Fact]
    public async Task ACategoryNoRunOfTheRoleRaisedIsNotReturned()
    {
        // Arrange
        await FailAsync(Active(), T0);

        // Act
        WorkerRunMetrics metrics = await MetricsAsync();

        // Assert
        metrics.Metrics.ShouldNotContain(metric => metric.Id == WorkerMetricIds.Failures("implement", FailureCategory.TimedOutToken).Id);
    }
}
