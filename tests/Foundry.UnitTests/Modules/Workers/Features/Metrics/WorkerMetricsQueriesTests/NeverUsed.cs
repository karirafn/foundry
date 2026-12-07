using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.ValueObjects;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Metrics.WorkerMetricsQueriesTests;

public sealed class NeverUsed : WorkerMetricsQueriesFixture
{
    [Fact]
    public async Task ACategoryRaisedOnlyBeforeTheWindowIsListedBeyondEverButNotEver()
    {
        // Arrange
        await FailAsync(Active(), WindowStart.AddDays(-3), new FailureReason.TimedOut());
        await FailAsync(Active(), T0, new FailureReason.NonZeroExit(1));

        // Act
        WorkerRunMetrics metrics = await MetricsAsync();

        // Assert
        WorkerNeverUsedTokens beyondEver = metrics.NeverUsed.Single(list => list.Definition == WorkerMetricIds.NeverUsedFailureCategoriesWindowBeyondEver);
        WorkerNeverUsedTokens ever = metrics.NeverUsed.Single(list => list.Definition == WorkerMetricIds.NeverUsedFailureCategoriesEver);
        beyondEver.ShouldSatisfyAllConditions(
            () => beyondEver.Tokens.ShouldBe([FailureCategory.TimedOutToken]),
            () => beyondEver.DeclaredCount.ShouldBe(FailureCategory.All.Count),
            () => ever.Tokens.ShouldNotContain(FailureCategory.TimedOutToken),
            () => ever.Tokens.ShouldNotContain(FailureCategory.NonZeroExitToken),
            () => ever.Tokens.ShouldContain(FailureCategory.CancelledToken));
    }

    [Fact]
    public async Task ACategoryRaisedBeforeAndInTheWindowIsNotListedBeyondEver()
    {
        // Arrange
        await FailAsync(Active(), WindowStart.AddDays(-3), new FailureReason.TimedOut());
        await FailAsync(Active(), T0, new FailureReason.TimedOut());

        // Act
        WorkerRunMetrics metrics = await MetricsAsync();

        // Assert
        metrics.NeverUsed.Single(list => list.Definition == WorkerMetricIds.NeverUsedFailureCategoriesWindowBeyondEver)
            .Tokens.ShouldBeEmpty();
    }
}
