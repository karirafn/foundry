using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.ValueObjects;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Metrics.WorkerMetricsQueriesTests;

public sealed class Verdicts : WorkerMetricsQueriesFixture
{
    [Fact]
    public async Task EachVerdictStateIsCountedPerRoleOverTheRolesRuns()
    {
        // Arrange
        await CompleteAsync(Active(), T0, verdict: RunVerdict.Done([]));
        await CompleteAsync(Active(), T0, verdict: RunVerdict.Done([]));
        await CompleteAsync(Active(), T0, verdict: RunVerdict.Missing());
        await FailAsync(Active(), T0);
        await CompleteAsync(Active(WorkerRole.Triage), T0, verdict: RunVerdict.Invalid());

        // Act
        WorkerRunMetrics metrics = await MetricsAsync();

        // Assert
        string[] states = ["done", "needs_input", "missing", "invalid", "none"];
        states.Select(state => Metric(metrics, WorkerMetricIds.Verdicts("implement", state)))
            .Select(metric => (metric.Value, metric.Denominator))
            .ShouldBe([(2m, 4), (0m, 4), (1m, 4), (0m, 4), (1m, 4)]);
    }

    [Fact]
    public async Task ARoleWithNoRunInTheWindowHasNoVerdictFigures()
    {
        // Arrange
        await CompleteAsync(Active(), T0, verdict: RunVerdict.Done([]));

        // Act
        WorkerRunMetrics metrics = await MetricsAsync();

        // Assert
        metrics.Metrics.ShouldNotContain(metric => metric.Id.StartsWith("workers.verdicts.review.", StringComparison.Ordinal));
    }
}
