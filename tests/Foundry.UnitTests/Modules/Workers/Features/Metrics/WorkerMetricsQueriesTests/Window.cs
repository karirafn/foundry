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
    public async Task AnEmptyWindowReturnsNoFiguresAndEveryCategoryAsNeverRaisedAndNoneBeyondEver()
    {
        // Act
        WorkerRunMetrics metrics = await MetricsAsync();

        // Assert
        metrics.ShouldSatisfyAllConditions(
            () => metrics.Metrics.ShouldBeEmpty(),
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
        metrics.Metrics.ShouldBeEmpty();
    }

    [Fact]
    public async Task ARunStillInFlightIsLeftOut()
    {
        // Arrange
        await SeedInFlightAsync(Active());

        // Act
        WorkerRunMetrics metrics = await MetricsAsync();

        // Assert
        metrics.Metrics.ShouldBeEmpty();
    }
}
