using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Workers.Contracts;

using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Features.Metrics.IssueMetricsQueriesTests;

public sealed class Demand : IssueMetricsQueriesFixture
{
    private async Task<ReviewIssue> RevisedToReviewAsync(FreshQueuedIssue queued, DateTimeOffset start)
    {
        ChecksPendingIssue checksPending = await ChecksPendingAsync(queued, start);
        RevisionQueuedIssue revisionQueued = await FixChecksAsync(checksPending, start.AddMinutes(30));
        ChecksPendingIssue revised = await RunRevisionAsync(revisionQueued, start.AddMinutes(40));
        return await ToReviewAsync(revised, new ChecksOutcome.Passed(), start.AddMinutes(60));
    }

    private async Task<ReviewIssue> FirstRoundToReviewAsync(FreshQueuedIssue queued, DateTimeOffset start)
    {
        ChecksPendingIssue checksPending = await ChecksPendingAsync(queued, start);
        return await ToReviewAsync(checksPending, new ChecksOutcome.Passed(), start.AddMinutes(30));
    }

    private FreshQueuedIssue RoutineQueued() =>
        (FreshQueuedIssue)NewIssue().TriageInProgress().MarkReady(
            new TriageVerdict.Ready(IssueKind.Feature, T0, ImplementDemand.Routine),
            [],
            T0);

    [Fact]
    public async Task EscalationsInTheWindowAreCountedByCause()
    {
        // Arrange
        ChecksPendingIssue escalated = await ChecksPendingAsync(NewIssue().FreshQueued(), T0);
        await FixChecksAsync(escalated, T0.AddMinutes(30));
        DateTimeOffset before = WindowStart.AddDays(-2);
        ChecksPendingIssue escalatedBefore = await ChecksPendingAsync(NewIssue(at: before).FreshQueued(), before);
        await FixChecksAsync(escalatedBefore, before.AddMinutes(30));

        // Act
        IssueLifecycleMetrics metrics = await MetricsAsync();

        // Assert
        IssueMetric total = Metric(metrics, IssueMetricIds.DemandEscalations);
        (total.Value, total.UnknownCount).ShouldBe((1m, 0));
        total.IssueIds.ShouldBe([escalated.Id]);
        IssueMetric failedChecks = Metric(metrics, IssueMetricIds.DemandEscalationsByCause("failed_checks"));
        (failedChecks.Value, failedChecks.Denominator).ShouldBe((1m, 1));
        Metric(metrics, IssueMetricIds.DemandEscalationsByCause("review_findings")).Value.ShouldBe(0m);
    }

    [Fact]
    public async Task AnEscalationWithNoRecordedTimeIsUnknownNotCounted()
    {
        // Arrange
        ChecksPendingIssue legacy = await ChecksPendingAsync(NewIssue().FreshQueued(), T0);
        await FixChecksAsync(legacy, T0.AddMinutes(30));
        await Db.Database.ExecuteSqlRawAsync(
            "UPDATE issues SET demand_escalated_at = NULL, demand_escalation_cause = NULL",
            Ct);

        // Act
        IssueLifecycleMetrics metrics = await MetricsAsync();

        // Assert
        IssueMetric total = Metric(metrics, IssueMetricIds.DemandEscalations);
        (total.Value, total.UnknownCount).ShouldBe((0m, 1));
    }

    [Fact]
    public async Task ALegacyEscalationWithNoActivityInTheWindowIsNotUnknown()
    {
        // Arrange
        DateTimeOffset before = WindowStart.AddDays(-2);
        ChecksPendingIssue legacy = await ChecksPendingAsync(NewIssue(at: before).FreshQueued(), before);
        await FixChecksAsync(legacy, before.AddMinutes(30));
        await Db.Database.ExecuteSqlRawAsync(
            "UPDATE issues SET demand_escalated_at = NULL, demand_escalation_cause = NULL",
            Ct);

        // Act
        IssueLifecycleMetrics metrics = await MetricsAsync();

        // Assert
        IssueMetric total = Metric(metrics, IssueMetricIds.DemandEscalations);
        (total.Value, total.UnknownCount).ShouldBe((0m, 0));
    }

    [Fact]
    public async Task DemandingIssuesCompletedInRoundOneNeededNoRevision()
    {
        // Arrange
        ReviewIssue noRevision = await FirstRoundToReviewAsync(NewIssue().FreshQueued(), T0);
        await StepAsync(noRevision, noRevision.ReactToProviderIssueClosed(pullRequestMerged: false, T0.AddHours(2))!);
        ReviewIssue revised = await RevisedToReviewAsync(NewIssue().FreshQueued(), T0);
        await StepAsync(revised, revised.ReactToProviderIssueClosed(pullRequestMerged: false, T0.AddHours(3))!);
        ReviewIssue routine = await FirstRoundToReviewAsync(RoutineQueued(), T0);
        await StepAsync(routine, routine.ReactToProviderIssueClosed(pullRequestMerged: false, T0.AddHours(4))!);

        // Act
        IssueLifecycleMetrics metrics = await MetricsAsync();

        // Assert
        IssueMetric demanding = Metric(metrics, IssueMetricIds.DemandingWithoutRevision);
        (demanding.Value, demanding.Denominator).ShouldBe((1m, 2));
        demanding.IssueIds.ShouldBe([noRevision.Id]);
    }
}
