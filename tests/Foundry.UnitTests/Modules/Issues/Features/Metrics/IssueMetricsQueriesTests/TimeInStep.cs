using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Workers.Contracts;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Features.Metrics.IssueMetricsQueriesTests;

public sealed class TimeInStep : IssueMetricsQueriesFixture
{
    [Fact]
    public async Task AFinishedStayLastsFromItsFirstRowToTheNextRowOnAnotherStep()
    {
        // Arrange
        ChecksPendingIssue checksPending = await ChecksPendingAsync(NewIssue().FreshQueued(), T0);
        await ToReviewAsync(checksPending, new ChecksOutcome.Passed(), T0.AddMinutes(30));

        // Act
        IssueLifecycleMetrics metrics = await MetricsAsync();

        // Assert
        string[] steps = ["queued", "implement", "rebase", "checks"];
        steps.Select(step => Metric(metrics, IssueMetricIds.TimeInStepP50(step)))
            .Select(metric => (metric.Value, metric.Denominator))
            .ShouldBe([(600m, 1), (600m, 1), (300m, 1), (300m, 1)]);
        Metric(metrics, IssueMetricIds.TimeInStepP50("checks")).IssueIds.ShouldBe([checksPending.Id]);
    }

    [Fact]
    public async Task AnOpenStayAtTheWindowsEndIsExcluded()
    {
        // Arrange
        ChecksPendingIssue checksPending = await ChecksPendingAsync(NewIssue().FreshQueued(), T0);
        await ToReviewAsync(checksPending, new ChecksOutcome.Passed(), T0.AddMinutes(30));

        // Act
        IssueLifecycleMetrics metrics = await MetricsAsync();

        // Assert
        IssueMetric review = Metric(metrics, IssueMetricIds.TimeInStepP90("review"));
        (review.Value, review.Denominator).ShouldBe((null, 0));
    }

    [Fact]
    public async Task TheStepsAfterDoneThatNoIssueOccupiesHaveNoMetric()
    {
        // Arrange
        await AddAsync(NewIssue().FreshQueued());

        // Act
        IssueLifecycleMetrics metrics = await MetricsAsync();

        // Assert
        metrics.Metrics.Select(metric => metric.Id)
            .Where(id => id.StartsWith("issues.time_in_step.", StringComparison.Ordinal))
            .ShouldNotContain(id => id.Contains("postmortem", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ASingleRowLogHasNoStay()
    {
        // Arrange
        await AddAsync(NewIssue().FreshQueued());

        // Act
        IssueLifecycleMetrics metrics = await MetricsAsync();

        // Assert
        Metric(metrics, IssueMetricIds.TimeInStepP50("queued")).Denominator.ShouldBe(0);
    }

    [Fact]
    public async Task ConsecutiveRowsOnOneStepAreOneStay()
    {
        // Arrange
        ChecksPendingIssue checksPending = await ChecksPendingAsync(NewIssue().FreshQueued(), T0);
        RevisionQueuedIssue revisionQueued = await FixChecksAsync(checksPending, T0.AddMinutes(30));
        RevisionBlockedIssue blocked = await StepAsync(revisionQueued, revisionQueued.Block([7], T0.AddMinutes(40)));
        RevisionQueuedIssue unblocked = await StepAsync(blocked, blocked.Unblock(T0.AddMinutes(50)));
        await StepAsync(unblocked, unblocked.Claim(WorkerRunId.New(), T0.AddMinutes(60)));

        // Act
        IssueLifecycleMetrics metrics = await MetricsAsync();

        // Assert
        IssueMetric p90 = Metric(metrics, IssueMetricIds.TimeInStepP90("queued"));
        (p90.Value, p90.Denominator).ShouldBe((1800m, 2));
    }

    [Fact]
    public async Task PercentilesAreNearestRankOverTheFinishedStays()
    {
        // Arrange
        await ChecksPendingAsync(NewIssue().FreshQueued(), T0);
        FreshQueuedIssue slow = await AddAsync(NewIssue().FreshQueued());
        await StepAsync(slow, slow.Claim(WorkerRunId.New(), T0.AddMinutes(30)));

        // Act
        IssueLifecycleMetrics metrics = await MetricsAsync();

        // Assert
        IssueMetric p50 = Metric(metrics, IssueMetricIds.TimeInStepP50("queued"));
        IssueMetric p90 = Metric(metrics, IssueMetricIds.TimeInStepP90("queued"));
        (p50.Value, p90.Value, p90.Denominator).ShouldBe((600m, 1800m, 2));
    }

    [Fact]
    public async Task AStayBeganBeforeTheWindowStartsAtItsFirstRowInTheWindow()
    {
        // Arrange
        FreshQueuedIssue queued = await AddAsync(NewIssue(at: WindowStart.AddHours(-1)).FreshQueued());
        InProgressIssue inProgress = await StepAsync(queued, queued.Claim(WorkerRunId.New(), T0));
        await StepAsync(
            inProgress,
            inProgress.MarkRebasePending("feat/1-test", "https://github.com/owner/repo/pull/1", T0, T0.AddMinutes(15)));

        // Act
        IssueLifecycleMetrics metrics = await MetricsAsync();

        // Assert
        Metric(metrics, IssueMetricIds.TimeInStepP50("queued")).Denominator.ShouldBe(0);
        Metric(metrics, IssueMetricIds.TimeInStepP50("implement")).Value.ShouldBe(900m);
    }
}
