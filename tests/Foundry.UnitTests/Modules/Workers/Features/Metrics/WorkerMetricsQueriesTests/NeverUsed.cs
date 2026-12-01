using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.ValueObjects;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Metrics.WorkerMetricsQueriesTests;

public sealed class NeverUsed : WorkerMetricsQueriesFixture
{
    [Fact]
    public async Task ACategoryRaisedOnlyBeforeTheWindowIsNeverRaisedInTheWindowButWasRaisedEver()
    {
        // Arrange
        await FailAsync(Active(), WindowStart.AddDays(-3), new FailureReason.TimedOut());
        await FailAsync(Active(), T0, new FailureReason.NonZeroExit(1));

        // Act
        WorkerRunMetrics metrics = await MetricsAsync();

        // Assert
        WorkerNeverUsedTokens window = metrics.NeverUsed.Single(list => list.Definition == WorkerMetricIds.NeverUsedFailureCategoriesInWindow);
        WorkerNeverUsedTokens ever = metrics.NeverUsed.Single(list => list.Definition == WorkerMetricIds.NeverUsedFailureCategoriesEver);
        window.ShouldSatisfyAllConditions(
            () => window.Tokens.ShouldContain(FailureCategory.TimedOutToken),
            () => window.Tokens.ShouldNotContain(FailureCategory.NonZeroExitToken),
            () => window.DeclaredCount.ShouldBe(FailureCategory.All.Count),
            () => ever.Tokens.ShouldNotContain(FailureCategory.TimedOutToken),
            () => ever.Tokens.ShouldNotContain(FailureCategory.NonZeroExitToken),
            () => ever.Tokens.ShouldContain(FailureCategory.CancelledToken));
    }
}
