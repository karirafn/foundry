using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Features.Metrics.IssueMetricsQueriesTests;

public sealed class Revisions : IssueMetricsQueriesFixture
{
    private readonly MonitoredRepositoryId _firstRepository = MonitoredRepositoryId.New();
    private readonly MonitoredRepositoryId _secondRepository = MonitoredRepositoryId.New();

    [Fact]
    public async Task ARevisionIsCountedOnceUnderItsTriggerWhenItsRoundStartsInTheWindow()
    {
        // Arrange
        ChecksPendingIssue checksPending = await ChecksPendingAsync(NewIssue(_firstRepository).FreshQueued(), T0);
        RevisionQueuedIssue revisionQueued = await FixChecksAsync(checksPending, T0.AddMinutes(30));
        RevisionBlockedIssue blocked = await StepAsync(revisionQueued, revisionQueued.Block([7], T0.AddMinutes(40)));
        RevisionQueuedIssue unblocked = await StepAsync(blocked, blocked.Unblock(T0.AddMinutes(50)));
        await StepAsync(unblocked, unblocked.Claim(WorkerRunId.New(), T0.AddMinutes(60)));

        // Act
        IssueLifecycleMetrics metrics = await MetricsAsync();

        // Assert
        IssueMetric failedChecks = Metric(metrics, IssueMetricIds.RevisionsByTrigger("failed_checks"));
        (failedChecks.Value, failedChecks.Denominator).ShouldBe((1m, 1));
        failedChecks.IssueIds.ShouldBe([checksPending.Id]);
    }

    [Fact]
    public async Task EveryTriggerKindIsListedAndCountsItsOwnRevisions()
    {
        // Arrange
        ChecksPendingIssue fixedChecks = await ChecksPendingAsync(NewIssue(_firstRepository).FreshQueued(), T0);
        await FixChecksAsync(fixedChecks, T0.AddMinutes(30));
        ChecksPendingIssue reviewed = await ChecksPendingAsync(NewIssue(_secondRepository).FreshQueued(), T0);
        ReviewIssue review = await ToReviewAsync(reviewed, new ChecksOutcome.Passed(), T0.AddMinutes(30));
        await StepAsync(review, review.Revise([new ReviewComment("Please rename it.")], T0.AddMinutes(40)));

        // Act
        IssueLifecycleMetrics metrics = await MetricsAsync();

        // Assert
        string[] kinds = ["review_feedback", "review_findings", "failed_checks", "rebase_conflict", "input_provided", "spec_changed"];
        kinds.Select(kind => Metric(metrics, IssueMetricIds.RevisionsByTrigger(kind)))
            .Select(metric => (metric.Value, metric.Denominator))
            .ShouldBe([(1m, 2), (0m, 2), (1m, 2), (0m, 2), (0m, 2), (0m, 2)]);
    }

    [Fact]
    public async Task ARepositoryScopedCountCarriesTheRepositoryAndOnlyItsIssues()
    {
        // Arrange
        ChecksPendingIssue first = await ChecksPendingAsync(NewIssue(_firstRepository).FreshQueued(), T0);
        await FixChecksAsync(first, T0.AddMinutes(30));
        ChecksPendingIssue second = await ChecksPendingAsync(NewIssue(_secondRepository).FreshQueued(), T0);
        ReviewIssue review = await ToReviewAsync(second, new ChecksOutcome.Passed(), T0.AddMinutes(30));
        await StepAsync(review, review.Revise([new ReviewComment("Please rename it.")], T0.AddMinutes(40)));

        // Act
        IssueLifecycleMetrics metrics = await MetricsAsync();

        // Assert
        IssueMetric firstRepository = Metric(metrics, IssueMetricIds.RevisionsByTrigger("failed_checks"), _firstRepository);
        (firstRepository.Value, firstRepository.Denominator, firstRepository.RepositoryId).ShouldBe((1m, 1, _firstRepository));
        firstRepository.IssueIds.ShouldBe([first.Id]);
        Metric(metrics, IssueMetricIds.RevisionsByTrigger("failed_checks"), _secondRepository).Value.ShouldBe(0m);
    }

    [Fact]
    public async Task ARoundThatStartedBeforeTheWindowIsNotCountedAgainForItsLaterRows()
    {
        // Arrange
        DateTimeOffset before = WindowStart.AddHours(-2);
        ChecksPendingIssue checksPending = await ChecksPendingAsync(NewIssue(_firstRepository, before).FreshQueued(), before);
        RevisionQueuedIssue revisionQueued = await FixChecksAsync(checksPending, before.AddMinutes(30));
        await StepAsync(revisionQueued, revisionQueued.Claim(WorkerRunId.New(), T0));

        // Act
        IssueLifecycleMetrics metrics = await MetricsAsync();

        // Assert
        Metric(metrics, IssueMetricIds.RevisionsByTrigger("failed_checks")).Value.ShouldBe(0m);
    }

    [Fact]
    public async Task RoundsAreReportedAsTheHighestRoundPerIssueAndTheirDistribution()
    {
        // Arrange
        ChecksPendingIssue revised = await ChecksPendingAsync(NewIssue(_firstRepository).FreshQueued(), T0);
        await FixChecksAsync(revised, T0.AddMinutes(30));
        ChecksPendingIssue firstRound = await ChecksPendingAsync(NewIssue(_firstRepository).FreshQueued(), T0);
        ChecksPendingIssue otherRepository = await ChecksPendingAsync(NewIssue(_secondRepository).FreshQueued(), T0);

        // Act
        IssueLifecycleMetrics metrics = await MetricsAsync();

        // Assert
        IssueMetric max = Metric(metrics, IssueMetricIds.RoundsMax);
        (max.Value, max.Denominator).ShouldBe((2m, 3));
        max.IssueIds.ShouldBe([revised.Id]);
        IssueMetric roundOne = Metric(metrics, IssueMetricIds.RoundsDistribution(1), _firstRepository);
        (roundOne.Value, roundOne.Denominator, roundOne.RepositoryId).ShouldBe((1m, 2, _firstRepository));
        roundOne.IssueIds.ShouldBe([firstRound.Id]);
        Metric(metrics, IssueMetricIds.RoundsDistribution(1)).Value.ShouldBe(2m);
        Metric(metrics, IssueMetricIds.RoundsMax, _secondRepository).Value.ShouldBe(1m);
        Metric(metrics, IssueMetricIds.RoundsDistribution(1), _secondRepository).IssueIds.ShouldBe([otherRepository.Id]);
    }
}
