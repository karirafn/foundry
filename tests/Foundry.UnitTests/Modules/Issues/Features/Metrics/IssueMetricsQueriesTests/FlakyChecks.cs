using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Contracts;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Features.Metrics.IssueMetricsQueriesTests;

public sealed class FlakyChecks : IssueMetricsQueriesFixture
{
    private readonly MonitoredRepositoryId _repository = MonitoredRepositoryId.New();

    private async Task<ChecksPendingIssue> RerunAsync(DateTimeOffset start)
    {
        ChecksPendingIssue checksPending = await ChecksPendingAsync(NewIssue(_repository).FreshQueued(), start);
        ReviewIssue unfinished = await ToReviewAsync(checksPending, new ChecksOutcome.Unfinished(), start.AddMinutes(30));
        return await StepAsync(unfinished, unfinished.RecheckAfterChecksPassed(start.AddMinutes(40))!);
    }

    [Fact]
    public async Task ChecksThatPassAfterARerunWithNoRevisionAreAFlakyCase()
    {
        // Arrange
        ChecksPendingIssue rerun = await RerunAsync(T0);
        await ToReviewAsync(rerun, new ChecksOutcome.Passed(), T0.AddMinutes(50));

        // Act
        IssueLifecycleMetrics metrics = await MetricsAsync();

        // Assert
        IssueMetric flaky = Metric(metrics, IssueMetricIds.FlakyChecks, _repository);
        (flaky.Value, flaky.Denominator, flaky.RepositoryId).ShouldBe((1m, 1, _repository));
        flaky.IssueIds.ShouldBe([rerun.Id]);
        Metric(metrics, IssueMetricIds.FlakyChecks).Value.ShouldBe(1m);
    }

    [Fact]
    public async Task ARevisionBetweenTheRerunAndThePassIsNoFlakyCase()
    {
        // Arrange
        ChecksPendingIssue rerun = await RerunAsync(T0);
        RevisionQueuedIssue revisionQueued = await FixChecksAsync(rerun, T0.AddMinutes(50));
        ChecksPendingIssue revised = await RunRevisionAsync(revisionQueued, T0.AddMinutes(60));
        await ToReviewAsync(revised, new ChecksOutcome.Passed(), T0.AddMinutes(80));

        // Act
        IssueLifecycleMetrics metrics = await MetricsAsync();

        // Assert
        IssueMetric flaky = Metric(metrics, IssueMetricIds.FlakyChecks, _repository);
        (flaky.Value, flaky.Denominator).ShouldBe((0m, 1));
    }
}
