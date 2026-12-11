using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.ValueObjects;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Metrics.WorkerMetricsQueriesTests;

public sealed class Window : WorkerMetricsQueriesFixture
{
    [Fact]
    public async Task AWindowThatDoesNotEndAfterItStartsIsRejected()
    {
        // Act & Assert
        await Should.ThrowAsync<ArgumentException>(() => Sut.GetRunMetricsAsync(T0, T0, Ct));
    }

    [Fact]
    public async Task AnEmptyWindowReturnsOnlyTheEmptyAlwaysReturnedFiguresAndEveryCategoryAsNeverRaisedAndNoneBeyondEver()
    {
        // Act
        WorkerRunMetrics metrics = await MetricsAsync();

        // Assert
        metrics.ShouldSatisfyAllConditions(
            () => ShouldCountNoRun(metrics),
            () => metrics.NeverUsed.Single(list => list.Definition == WorkerMetricIds.NeverUsedFailureCategoriesEver)
                .Tokens.ShouldBe(FailureCategory.All.Select(category => category.Value)),
            () => metrics.NeverUsed.Single(list => list.Definition == WorkerMetricIds.NeverUsedFailureCategoriesWindowBeyondEver)
                .Tokens.ShouldBeEmpty());
    }

    [Fact]
    public async Task ARunThatEndedAtTheWindowsEndIsOutsideIt()
    {
        // Arrange
        await CompleteAsync(Active(), WindowEnd, verdict: RunVerdict.Done([]));
        await FailAsync(Active(), WindowStart.AddTicks(-1));

        // Act
        WorkerRunMetrics metrics = await MetricsAsync();

        // Assert
        ShouldCountNoRun(metrics);
    }

    [Fact]
    public async Task ARunStillInFlightIsLeftOut()
    {
        // Arrange
        await SeedInFlightAsync(Active());

        // Act
        WorkerRunMetrics metrics = await MetricsAsync();

        // Assert
        ShouldCountNoRun(metrics);
    }

    /// <summary>
    /// The phase totals and the failure rate are always returned, so a window with no terminal run returns only those,
    /// counting none, besides the paused hours, which no run feeds.
    /// </summary>
    private static void ShouldCountNoRun(WorkerRunMetrics metrics) =>
        metrics.Metrics
            .Where(metric => !metric.Id.StartsWith("workers.dispatch_paused_hours.", StringComparison.Ordinal))
            .ShouldAllBe(metric =>
                (metric.Id.StartsWith("workers.phases.", StringComparison.Ordinal) || metric.Id == WorkerMetricIds.FailureRate.Id)
                && (metric.Value == null || metric.Value == 0)
                && metric.Denominator == 0
                && metric.UnknownCount == 0
                && metric.RunIds.Count == 0);
}
