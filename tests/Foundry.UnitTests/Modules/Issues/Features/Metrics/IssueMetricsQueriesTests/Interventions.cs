using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.ValueObjects;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Features.Metrics.IssueMetricsQueriesTests;

public sealed class Interventions : IssueMetricsQueriesFixture
{
    [Fact]
    public async Task OperatorRowsAreCountedByTheStateTheyEntered()
    {
        // Arrange
        FailedIssue failed = await AddAsync(NewIssue().Failed());
        await StepAsync(failed, failed.Retry(T0.AddHours(1)), TransitionOrigin.Operator);
        FailedIssue other = await AddAsync(NewIssue().Failed());
        await StepAsync(other, other.Retry(T0.AddHours(2)), TransitionOrigin.System);

        // Act
        IssueLifecycleMetrics metrics = await MetricsAsync();

        // Assert
        IssueMetric total = Metric(metrics, IssueMetricIds.OperatorInterventions);
        (total.Value, total.Denominator, total.UnknownCount).ShouldBe((1m, 4, 0));
        IssueMetric queued = Metric(metrics, IssueMetricIds.OperatorInterventionsByState("queued"));
        (queued.Value, queued.Denominator).ShouldBe((1m, 4));
        queued.IssueIds.ShouldBe([failed.Id]);
    }

    [Fact]
    public async Task ARowWithNoRecordedActorIsUnknownNeverSystem()
    {
        // Arrange
        FailedIssue failed = await AddAsync(NewIssue().Failed());
        await StepAsync(failed, failed.Retry(T0.AddHours(1)), TransitionOrigin.Operator);
        await AddAsync(NewIssue().Failed());
        await ForgetNewestRowActorAsync();

        // Act
        IssueLifecycleMetrics metrics = await MetricsAsync();

        // Assert
        IssueMetric total = Metric(metrics, IssueMetricIds.OperatorInterventions);
        (total.Value, total.Denominator, total.UnknownCount).ShouldBe((1m, 2, 1));
    }

    [Fact]
    public async Task WhenNoRowRecordsAnActorTheCountIsUnknown()
    {
        // Arrange
        await AddAsync(NewIssue().Failed());
        await ForgetNewestRowActorAsync();

        // Act
        IssueLifecycleMetrics metrics = await MetricsAsync();

        // Assert
        IssueMetric total = Metric(metrics, IssueMetricIds.OperatorInterventions);
        (total.Value, total.Denominator, total.UnknownCount).ShouldBe((null, 0, 1));
    }
}
