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
    public async Task RunsWithAFailedCallOfAnyToolAreCountedOnceUnderTheAllKey()
    {
        // Arrange
        await CompleteAsync(Active(toolErrors: Counts(failed: new() { ["Bash"] = 2 })), T0);
        await FailAsync(Active(toolErrors: Counts(failed: new() { ["Bash"] = 1, ["Edit"] = 1 })), T0);
        await CompleteAsync(Active(toolErrors: ToolErrorCounts.None), T0);
        await CompleteAsync(Active(), T0);

        // Act
        WorkerRunMetrics metrics = await MetricsAsync();

        // Assert
        WorkerMetric all = Metric(metrics, WorkerMetricIds.RunsWithFailedCall(WorkerMetricIds.AllToolsKey));
        (all.Value, all.Denominator, all.UnknownCount, all.RunIds.Count).ShouldBe((2m, 3, 1, 2));
    }

    [Fact]
    public async Task WhenNoCapturedRunHadAFailedCall_TheAllKeyIsZero()
    {
        // Arrange
        await CompleteAsync(Active(toolErrors: ToolErrorCounts.None), T0);
        await CompleteAsync(Active(), T0);

        // Act
        WorkerRunMetrics metrics = await MetricsAsync();

        // Assert
        WorkerMetric all = Metric(metrics, WorkerMetricIds.RunsWithFailedCall(WorkerMetricIds.AllToolsKey));
        (all.Value, all.Denominator, all.UnknownCount).ShouldBe((0m, 1, 1));
    }

    [Fact]
    public async Task WhenNoRunHasACapturedTranscript_TheAllKeyIsUnknown()
    {
        // Arrange
        await CompleteAsync(Active(), T0);

        // Act
        WorkerRunMetrics metrics = await MetricsAsync();

        // Assert
        WorkerMetric all = Metric(metrics, WorkerMetricIds.RunsWithFailedCall(WorkerMetricIds.AllToolsKey));
        (all.Value, all.Denominator, all.UnknownCount).ShouldBe((null, 0, 1));
    }

    [Fact]
    public async Task WhenTheWindowHasNoRuns_TheAllKeyIsNotEmitted()
    {
        // Act
        WorkerRunMetrics metrics = await MetricsAsync();

        // Assert
        metrics.Metrics.ShouldNotContain(metric => metric.Id == WorkerMetricIds.RunsWithFailedCall(WorkerMetricIds.AllToolsKey).Id);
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

    [Fact]
    public async Task StructuredOutputViolationsCountTheRunsOfEachRoleAndPath()
    {
        // Arrange
        await CompleteAsync(Active(WorkerRole.Review, toolErrors: Violations(new() { ["/pullRequest/summary"] = 2 })), T0);
        await FailAsync(Active(WorkerRole.Review, toolErrors: Violations(new() { ["/pullRequest/summary"] = 1, ["/outcome"] = 1 })), T0);
        await CompleteAsync(Active(WorkerRole.Review, toolErrors: ToolErrorCounts.None), T0);
        await CompleteAsync(Active(WorkerRole.Review), T0);
        await CompleteAsync(Active(WorkerRole.Implement, toolErrors: Violations(new() { ["/pullRequest/summary"] = 1 })), T0);

        // Act
        WorkerRunMetrics metrics = await MetricsAsync();

        // Assert
        WorkerMetric reviewSummary = Metric(metrics, WorkerMetricIds.StructuredOutputViolations(WorkerRole.Review.Name, "/pullRequest/summary"));
        WorkerMetric reviewOutcome = Metric(metrics, WorkerMetricIds.StructuredOutputViolations(WorkerRole.Review.Name, "/outcome"));
        WorkerMetric implementSummary = Metric(metrics, WorkerMetricIds.StructuredOutputViolations(WorkerRole.Implement.Name, "/pullRequest/summary"));
        reviewSummary.ShouldSatisfyAllConditions(
            () => (reviewSummary.Value, reviewSummary.Denominator, reviewSummary.UnknownCount, reviewSummary.RunIds.Count).ShouldBe((2m, 3, 1, 2)),
            () => (reviewOutcome.Value, reviewOutcome.Denominator, reviewOutcome.UnknownCount).ShouldBe((1m, 3, 1)),
            () => (implementSummary.Value, implementSummary.Denominator, implementSummary.UnknownCount).ShouldBe((1m, 1, 0)),
            () => metrics.Metrics.ShouldNotContain(metric => metric.Id == WorkerMetricIds.StructuredOutputViolations(WorkerRole.Implement.Name, "/outcome").Id));
    }

    [Fact]
    public async Task StructuredOutputViolationsLeaveTheFailedCallCountsUnchanged()
    {
        // Arrange
        await CompleteAsync(Active(WorkerRole.Review, toolErrors: Violations(new() { ["/pullRequest/summary"] = 2 })), T0);

        // Act
        WorkerRunMetrics metrics = await MetricsAsync();

        // Assert
        WorkerMetric calls = Metric(metrics, WorkerMetricIds.FailedToolCalls("StructuredOutput"));
        WorkerMetric runs = Metric(metrics, WorkerMetricIds.RunsWithFailedCall("StructuredOutput"));
        calls.ShouldSatisfyAllConditions(
            () => (calls.Value, calls.Denominator).ShouldBe((2m, 1)),
            () => (runs.Value, runs.Denominator).ShouldBe((1m, 1)));
    }

    private static ToolErrorCounts Violations(Dictionary<string, int> paths) =>
        ToolErrorCounts.Create(new Dictionary<string, int> { ["StructuredOutput"] = paths.Values.Sum() }, new Dictionary<string, int>(), paths);

    private static ToolErrorCounts Counts(Dictionary<string, int>? failed = null, Dictionary<string, int>? missing = null) =>
        ToolErrorCounts.Create(failed ?? [], missing ?? [], new Dictionary<string, int>());
}
