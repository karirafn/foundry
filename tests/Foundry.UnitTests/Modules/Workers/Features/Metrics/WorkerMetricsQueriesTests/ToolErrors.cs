using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.ValueObjects;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Metrics.WorkerMetricsQueriesTests;

public sealed class ToolErrors : WorkerMetricsQueriesFixture
{
    [Fact]
    public async Task FailedCallsAreSummedOverTheRunsWithACapturedTranscript()
    {
        // Arrange
        await CompleteAsync(Active(toolErrors: Counts(failed: new() { ["Bash"] = 2 })), T0);
        await FailAsync(Active(toolErrors: Counts(failed: new() { ["Bash"] = 1, ["Edit"] = 1 })), T0);
        await CompleteAsync(Active(toolErrors: ToolErrorCounts.None), T0);
        await CompleteAsync(Active(), T0);

        // Act
        WorkerRunMetrics metrics = await MetricsAsync();

        // Assert
        WorkerMetric calls = Metric(metrics, WorkerMetricIds.FailedToolCalls("Bash"));
        WorkerMetric runs = Metric(metrics, WorkerMetricIds.RunsWithFailedCall("Bash"));
        calls.ShouldSatisfyAllConditions(
            () => (calls.Value, calls.Denominator, calls.UnknownCount, calls.RunIds.Count).ShouldBe((3m, 3, 1, 2)),
            () => (runs.Value, runs.Denominator, runs.UnknownCount).ShouldBe((2m, 3, 1)));
    }

    [Fact]
    public async Task MissingBinariesAreSummedByBinary()
    {
        // Arrange
        await CompleteAsync(Active(toolErrors: Counts(missing: new() { ["dotnet"] = 3 })), T0);
        await CompleteAsync(Active(toolErrors: Counts(missing: new() { ["dotnet"] = 1, ["go"] = 1 })), T0);

        // Act
        WorkerRunMetrics metrics = await MetricsAsync();

        // Assert
        WorkerMetric dotnet = Metric(metrics, WorkerMetricIds.MissingBinaries("dotnet"));
        WorkerMetric dotnetRuns = Metric(metrics, WorkerMetricIds.RunsWithMissingBinary("dotnet"));
        dotnet.ShouldSatisfyAllConditions(
            () => (dotnet.Value, dotnet.Denominator).ShouldBe((4m, 2)),
            () => dotnetRuns.Value.ShouldBe(2m),
            () => Metric(metrics, WorkerMetricIds.MissingBinaries("go")).Value.ShouldBe(1m));
    }

    private static ToolErrorCounts Counts(Dictionary<string, int>? failed = null, Dictionary<string, int>? missing = null) =>
        ToolErrorCounts.Create(failed ?? [], missing ?? []);
}
