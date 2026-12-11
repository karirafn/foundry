using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Features.Metrics.IssueMetricsQueriesTests;

public sealed class LifecycleFigures : IssueMetricsQueriesFixture
{
    private const string HeadSha = "4f2c9e1a7b3d5f6e8a0c2b4d6f8e0a1c3b5d7f9e";

    private readonly MonitoredRepositoryId _repository = MonitoredRepositoryId.New();

    private async Task<ChecksPendingIssue> PushAsync(DateTimeOffset start, MonitoredRepositoryId? repository = null) =>
        await ChecksPendingAsync(NewIssue(repository ?? _repository, start).FreshQueued(), start);

    private Task<Issue> ResolveAsync(ChecksPendingIssue checksPending, ChecksOutcome outcome, DateTimeOffset at) =>
        StepAsync(checksPending, checksPending.ResolveVerdict(outcome, false, true, HeadSha, at));

    [Fact]
    public async Task DetectionToTheFirstTriageClaimIsMeasuredInSeconds()
    {
        // Arrange
        TriageQueuedIssue queued = await AddAsync(NewIssue(_repository, T0).TriageQueued());
        await StepAsync(queued, queued.Claim(WorkerRunId.New(), T0.AddSeconds(4)));

        // Act
        IssueLifecycleMetrics metrics = await MetricsAsync();

        // Assert
        IssueMetric p50 = Metric(metrics, IssueMetricIds.DetectionToClaimP50);
        (p50.Value, p50.Denominator, p50.UnknownCount).ShouldBe((4m, 1, 0));
        Metric(metrics, IssueMetricIds.DetectionToClaimP90).Value.ShouldBe(4m);
    }

    [Fact]
    public async Task AnIssueDetectedBeforeTheLogBeganIsUnknown()
    {
        // Arrange
        TriageQueuedIssue early = await AddAsync(NewIssue(_repository, T0).WithDetectedAt(T0.AddDays(-3)).TriageQueued());
        await StepAsync(early, early.Claim(WorkerRunId.New(), T0.AddSeconds(4)));

        // Act
        IssueLifecycleMetrics metrics = await MetricsAsync();

        // Assert
        IssueMetric p50 = Metric(metrics, IssueMetricIds.DetectionToClaimP50);
        (p50.Value, p50.Denominator, p50.UnknownCount).ShouldBe((null, 0, 1));
    }

    [Fact]
    public async Task AnIssueWithNoClaimRowInTheLogIsMeasuredToItsRecordedStart()
    {
        // Arrange
        await AddAsync(NewIssue(_repository, WindowStart).Detected());
        await AddAsync(NewIssue(_repository, T0).WithTransitionedAt(T0.AddSeconds(30)).FreshQueued());

        // Act
        IssueLifecycleMetrics metrics = await MetricsAsync();

        // Assert
        IssueMetric p50 = Metric(metrics, IssueMetricIds.DetectionToClaimP50);
        (p50.Value, p50.Denominator, p50.UnknownCount).ShouldBe((30m, 1, 0));
    }

    [Fact]
    public async Task AnIssueClaimedAgainKeepsItsFirstClaimAsItsStart()
    {
        // Arrange
        TriageQueuedIssue queued = await AddAsync(NewIssue(_repository, T0).TriageQueued());
        TriageInProgressIssue triaging = await StepAsync(queued, queued.Claim(WorkerRunId.New(), T0.AddSeconds(4)));
        FreshQueuedIssue ready = await StepAsync(
            triaging,
            (FreshQueuedIssue)triaging.MarkReady(new TriageVerdict.Ready(IssueKind.Feature, T0), [], T0.AddMinutes(1)));
        await StepAsync(ready, ready.Claim(WorkerRunId.New(), T0.AddMinutes(2)));

        // Act
        IssueLifecycleMetrics metrics = await MetricsAsync();

        // Assert
        IssueMetric p50 = Metric(metrics, IssueMetricIds.DetectionToClaimP50);
        (p50.Value, p50.Denominator, p50.UnknownCount).ShouldBe((4m, 1, 0));
    }

    [Fact]
    public async Task AnUnclaimedIssueIsNeitherCountedNorUnknown()
    {
        // Arrange
        await AddAsync(NewIssue(_repository, T0).TriageQueued());

        // Act
        IssueLifecycleMetrics metrics = await MetricsAsync();

        // Assert
        IssueMetric p50 = Metric(metrics, IssueMetricIds.DetectionToClaimP50);
        (p50.Value, p50.Denominator, p50.UnknownCount).ShouldBe((null, 0, 0));
    }

    [Fact]
    public async Task ChecksThatPassAfterAPushCountAsAPassForItsRunKind()
    {
        // Arrange
        ChecksPendingIssue pending = await PushAsync(T0);
        await ResolveAsync(pending, new ChecksOutcome.Passed(), T0.AddMinutes(30));

        // Act
        IssueLifecycleMetrics metrics = await MetricsAsync();

        // Assert
        IssueMetric first = Metric(metrics, IssueMetricIds.ChecksPassFirstPush, _repository);
        (first.Value, first.Denominator, first.UnknownCount).ShouldBe((1m, 1, 0));
        IssueMetric fresh = Metric(metrics, IssueMetricIds.ChecksPassByRunKind("fresh"));
        (fresh.Value, fresh.Denominator).ShouldBe((1m, 1));
    }

    [Fact]
    public async Task ChecksThatFailAfterAPushCountInTheDenominatorOnly()
    {
        // Arrange
        ChecksPendingIssue pending = await PushAsync(T0);
        await FixChecksAsync(pending, T0.AddMinutes(30));

        // Act
        IssueLifecycleMetrics metrics = await MetricsAsync();

        // Assert
        IssueMetric first = Metric(metrics, IssueMetricIds.ChecksPassFirstPush);
        (first.Value, first.Denominator).ShouldBe((0m, 1));
    }

    [Fact]
    public async Task APushWithNoChecksDetectedIsLeftOutOfTheDenominator()
    {
        // Arrange
        ChecksPendingIssue pending = await PushAsync(T0);
        await ResolveAsync(pending, new ChecksOutcome.NoneDetected(), T0.AddMinutes(30));

        // Act
        IssueLifecycleMetrics metrics = await MetricsAsync();

        // Assert
        IssueMetric first = Metric(metrics, IssueMetricIds.ChecksPassFirstPush);
        (first.Value, first.Denominator, first.UnknownCount).ShouldBe((0m, 0, 0));
    }

    [Fact]
    public async Task ARevisionPushIsGroupedByItsTriggerAndIsNotAFirstPush()
    {
        // Arrange
        ChecksPendingIssue pending = await PushAsync(T0);
        RevisionQueuedIssue revision = await FixChecksAsync(pending, T0.AddMinutes(30));
        ChecksPendingIssue revised = await RunRevisionAsync(revision, T0.AddMinutes(60));
        await ResolveAsync(revised, new ChecksOutcome.Passed(), T0.AddMinutes(90));

        // Act
        IssueLifecycleMetrics metrics = await MetricsAsync();

        // Assert
        IssueMetric byKind = Metric(metrics, IssueMetricIds.ChecksPassByRunKind("failed_checks"));
        (byKind.Value, byKind.Denominator).ShouldBe((1m, 1));
        IssueMetric first = Metric(metrics, IssueMetricIds.ChecksPassFirstPush);
        (first.Value, first.Denominator).ShouldBe((0m, 1));
    }

    [Fact]
    public async Task ARedReadThatPassesOnRerunWithNoRevisionIsAPass()
    {
        // Arrange
        ChecksPendingIssue pending = await PushAsync(T0);
        ReviewIssue red = await ToReviewAsync(pending, new ChecksOutcome.StillFailing([]), T0.AddMinutes(30));
        ChecksPendingIssue rerun = await StepAsync(red, red.RecheckAfterChecksPassed(T0.AddMinutes(40))!);
        await ResolveAsync(rerun, new ChecksOutcome.Passed(), T0.AddMinutes(50));

        // Act
        IssueLifecycleMetrics metrics = await MetricsAsync();

        // Assert
        IssueMetric first = Metric(metrics, IssueMetricIds.ChecksPassFirstPush);
        (first.Value, first.Denominator).ShouldBe((1m, 1));
    }

    [Fact]
    public async Task ARedReadWithNoRerunIsAFail()
    {
        // Arrange
        ChecksPendingIssue pending = await PushAsync(T0);
        await ToReviewAsync(pending, new ChecksOutcome.StillFailing([]), T0.AddMinutes(30));

        // Act
        IssueLifecycleMetrics metrics = await MetricsAsync();

        // Assert
        IssueMetric first = Metric(metrics, IssueMetricIds.ChecksPassFirstPush);
        (first.Value, first.Denominator).ShouldBe((0m, 1));
    }

    [Fact]
    public async Task APushWhoseNextRowIsAnythingElseIsUnknown()
    {
        // Arrange
        ChecksPendingIssue pending = await PushAsync(T0);
        await ToReviewAsync(pending, new ChecksOutcome.Unfinished(), T0.AddMinutes(30));

        // Act
        IssueLifecycleMetrics metrics = await MetricsAsync();

        // Assert
        IssueMetric first = Metric(metrics, IssueMetricIds.ChecksPassFirstPush);
        (first.Value, first.Denominator, first.UnknownCount).ShouldBe((0m, 0, 1));
    }

    [Fact]
    public async Task APushStillWaitingOnItsChecksIsLeftOut()
    {
        // Arrange
        await PushAsync(T0);

        // Act
        IssueLifecycleMetrics metrics = await MetricsAsync();

        // Assert
        IssueMetric first = Metric(metrics, IssueMetricIds.ChecksPassFirstPush);
        (first.Value, first.Denominator, first.UnknownCount).ShouldBe((0m, 0, 0));
    }

    [Fact]
    public async Task AnIssueWhoseHeadMovedHasOutsideCommitsSeenOnce()
    {
        // Arrange
        ChecksPendingIssue pending = await PushAsync(T0);
        ReviewIssue review = await ToReviewAsync(pending, new ChecksOutcome.Passed(), T0.AddMinutes(30));
        ChecksPendingIssue moved = await StepAsync(review, review.RecheckAfterHeadMoved(T0.AddMinutes(40)));
        ReviewIssue again = await ToReviewAsync(moved, new ChecksOutcome.Passed(), T0.AddMinutes(50));
        await StepAsync(again, again.RecheckAfterHeadMoved(T0.AddMinutes(60)));
        await PushAsync(T0.AddMinutes(5));

        // Act
        IssueLifecycleMetrics metrics = await MetricsAsync();

        // Assert
        IssueMetric outside = Metric(metrics, IssueMetricIds.OutsideCommits, _repository);
        (outside.Value, outside.Denominator, outside.IssueIds.Count).ShouldBe((1m, 2, 1));
        Metric(metrics, IssueMetricIds.OutsideCommits).Value.ShouldBe(1m);
    }

    [Theory]
    [InlineData(BranchDivergenceReason.BranchMoved, 1, 0)]
    [InlineData(BranchDivergenceReason.ForcePushProtected, 0, 0)]
    public async Task ADivergedBranchCountsUnlessForcePushProtected(BranchDivergenceReason reason, int seen, int unknown)
    {
        // Arrange
        ChecksPendingIssue pending = await PushAsync(T0);
        RevisionQueuedIssue revision = await FixChecksAsync(pending, T0.AddMinutes(30));
        RevisionInProgressIssue running = await StepAsync(revision, revision.Claim(WorkerRunId.New(), T0.AddMinutes(40)));
        await StepAsync(running, running.MarkBranchDiverged("side", reason, T0.AddMinutes(50)));

        // Act
        IssueLifecycleMetrics metrics = await MetricsAsync();

        // Assert
        IssueMetric outside = Metric(metrics, IssueMetricIds.OutsideCommits);
        (outside.Value, outside.UnknownCount).ShouldBe((seen, unknown));
    }
}
