using System.Text.Json.Nodes;

using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Verdicts;
using Foundry.Shared;

using Shouldly;

using Xunit;

using static Foundry.UnitTests.Modules.Workers.Features.Verdicts.ReviewVerdictTests.ReviewVerdictSamples;

namespace Foundry.UnitTests.Modules.Workers.Features.Metrics.WorkerMetricsQueriesTests;

public sealed class Phases : WorkerMetricsQueriesFixture
{
    private static readonly RunBase Base = new(CommitSha.From("1111111111111111111111111111111111111111"), null);

    [Fact]
    public async Task EachSinglePhaseIsTheNearestRankOverTheRunsThatReachedBothEnds()
    {
        // Arrange
        await PublishedRunAsync(phaseSeconds: 10);
        await PublishedRunAsync(phaseSeconds: 20);
        await PublishedRunAsync(phaseSeconds: 30);

        // Act
        WorkerRunMetrics metrics = await MetricsAsync();

        // Assert
        WorkerMetricDefinition[] p50s =
            [WorkerMetricIds.ClaimPhaseP50, WorkerMetricIds.StartPhaseP50, WorkerMetricIds.PublishPhaseP50, WorkerMetricIds.SettlePhaseP50];
        WorkerMetricDefinition[] p90s =
            [WorkerMetricIds.ClaimPhaseP90, WorkerMetricIds.StartPhaseP90, WorkerMetricIds.PublishPhaseP90, WorkerMetricIds.SettlePhaseP90];
        metrics.ShouldSatisfyAllConditions(
            () => p50s.Select(p50 => Metric(metrics, p50).Value).ShouldBe([20m, 20m, 20m, 20m]),
            () => p90s.Select(p90 => Metric(metrics, p90).Value).ShouldBe([30m, 30m, 30m, 30m]),
            () => p50s.Select(p50 => Metric(metrics, p50).Denominator).ShouldBe([3, 3, 3, 3]),
            () => p50s.Select(p50 => Metric(metrics, p50).UnknownCount).ShouldBe([0, 0, 0, 0]));
    }

    [Fact]
    public async Task PhasesThatNeedContainerTimesHaveNoDataOverAWindowEndingWhenTheyBeganToBeRecorded()
    {
        // Arrange
        DateTimeOffset to = WorkerMetricIds.ContainerTimesRecordedSince;

        // Act
        WorkerRunMetrics metrics = await Sut.GetRunMetricsAsync(to.AddDays(-1), to, Ct);

        // Assert
        WorkerMetricDefinition[] needing = [WorkerMetricIds.StartPhaseP50, WorkerMetricIds.PublishPhaseP90];
        WorkerMetricDefinition[] notNeeding = [WorkerMetricIds.ClaimPhaseP50, WorkerMetricIds.SettlePhaseP90];
        metrics.ShouldSatisfyAllConditions(
            () => needing.Select(definition => Metric(metrics, definition).NoData).ShouldBe([true, true]),
            () => notNeeding.Select(definition => Metric(metrics, definition).NoData).ShouldBe([false, false]));
    }

    [Fact]
    public async Task TheAgentPhaseHasNoDataOverAWindowEndingBeforeContainerTimesWereRecorded()
    {
        // Arrange
        await UnbranchedRunAsync(WorkerRole.Triage, agentSeconds: 40);

        // Act
        WorkerRunMetrics metrics = await MetricsAsync();

        // Assert
        WorkerMetric agent = Metric(metrics, WorkerMetricIds.AgentPhaseP50("triage"));
        (agent.Value, agent.NoData).ShouldBe((40m, true));
    }

    [Fact]
    public async Task PhasesOverAWindowEndingAfterContainerTimesWereRecordedHaveData()
    {
        // Arrange
        DateTimeOffset from = WorkerMetricIds.ContainerTimesRecordedSince;

        // Act
        WorkerRunMetrics metrics = await Sut.GetRunMetricsAsync(from, from.AddDays(1), Ct);

        // Assert
        Metric(metrics, WorkerMetricIds.StartPhaseP50).NoData.ShouldBeFalse();
    }

    [Fact]
    public async Task ARunThatNeverPublished_IsUnknownInThePublishAndSettlePhasesNotZero()
    {
        // Arrange
        await PublishedRunAsync(phaseSeconds: 10);
        await UnbranchedRunAsync(WorkerRole.Triage, agentSeconds: 40);

        // Act
        WorkerRunMetrics metrics = await MetricsAsync();

        // Assert
        WorkerMetric publish = Metric(metrics, WorkerMetricIds.PublishPhaseP50);
        WorkerMetric settle = Metric(metrics, WorkerMetricIds.SettlePhaseP90);
        metrics.ShouldSatisfyAllConditions(
            () => publish.Value.ShouldBe(10m),
            () => publish.Denominator.ShouldBe(1),
            () => publish.UnknownCount.ShouldBe(1),
            () => settle.Value.ShouldBe(10m),
            () => settle.UnknownCount.ShouldBe(1));
    }

    [Fact]
    public async Task ARunThatFailedBeforeItsStartAttempt_IsUnknownInEveryPhase()
    {
        // Arrange
        await FailAsync(Active(), T0);

        // Act
        WorkerRunMetrics metrics = await MetricsAsync();

        // Assert
        WorkerMetric claim = Metric(metrics, WorkerMetricIds.ClaimPhaseP50);
        claim.ShouldSatisfyAllConditions(
            () => claim.Value.ShouldBeNull(),
            () => claim.Denominator.ShouldBe(0),
            () => claim.UnknownCount.ShouldBe(1));
    }

    [Fact]
    public async Task TheAgentPhaseIsGroupedByRole()
    {
        // Arrange
        await UnbranchedRunAsync(WorkerRole.Triage, agentSeconds: 40);
        await UnbranchedRunAsync(WorkerRole.Triage, agentSeconds: 60);
        CompletedRun implement = await PublishedRunAsync(phaseSeconds: 10);

        // Act
        WorkerRunMetrics metrics = await MetricsAsync();

        // Assert
        WorkerMetric triage = Metric(metrics, WorkerMetricIds.AgentPhaseP50(WorkerRole.Triage.Name));
        metrics.ShouldSatisfyAllConditions(
            () => triage.Value.ShouldBe(40m),
            () => triage.Denominator.ShouldBe(2),
            () => Metric(metrics, WorkerMetricIds.AgentPhaseP90(WorkerRole.Triage.Name)).Value.ShouldBe(60m),
            () => Metric(metrics, WorkerMetricIds.AgentPhaseP50(WorkerRole.Implement.Name)).RunIds.ShouldBe([implement.Id]));
    }

    [Fact]
    public async Task ACarriedApprovalCountsInNoPhaseButInPrepare()
    {
        // Arrange
        CompletedRun original = await ReviewAsync();
        StartingRun next = Starting(WorkerRole.Review);
        next.RecordSuppliedReviewFacts(Facts());
        next.RecordPrepareDuration(TimeSpan.FromSeconds(3));
        await CompleteCarriedAsync(next, original.ReviewVerdict!.CarryTo("fedcba9876543210fedcba9876543210fedcba98", original.Id), T0.AddHours(1));

        // Act
        WorkerRunMetrics metrics = await MetricsAsync();

        // Assert
        WorkerMetric claim = Metric(metrics, WorkerMetricIds.ClaimPhaseP50);
        WorkerMetric prepare = metrics.Metrics.Single(m => m.Id == WorkerMetricIds.PrepareP90.Id && m.RepositoryId is null);
        metrics.ShouldSatisfyAllConditions(
            () => (claim.Denominator + claim.UnknownCount).ShouldBe(1),
            () => Metric(metrics, WorkerMetricIds.AgentPhaseP50(WorkerRole.Review.Name)).RunIds.ShouldBe([original.Id]),
            () => prepare.Value.ShouldBe(3m),
            () => prepare.RunIds.ShouldBe([next.Id]));
    }

    [Fact]
    public async Task PrepareIsReportedOverAllRunsAndOncePerPreparedRepository()
    {
        // Arrange
        MonitoredRepositoryId first = MonitoredRepositoryId.New();
        MonitoredRepositoryId second = MonitoredRepositoryId.New();
        await PreparedRunAsync(prepareSeconds: 1, first);
        await PreparedRunAsync(prepareSeconds: 2, first);
        await PreparedRunAsync(prepareSeconds: 8, second);
        await PreparedRunAsync(prepareSeconds: 9, repositoryId: null);
        await FailAsync(Active(), T0);

        // Act
        WorkerRunMetrics metrics = await MetricsAsync();

        // Assert
        List<WorkerMetric> prepare = [.. metrics.Metrics.Where(m => m.Id == WorkerMetricIds.PrepareP90.Id)];
        WorkerMetric total = prepare.Single(m => m.RepositoryId is null);
        prepare.ShouldSatisfyAllConditions(
            () => prepare.Count.ShouldBe(3),
            () => total.Value.ShouldBe(9m),
            () => total.Denominator.ShouldBe(4),
            () => total.UnknownCount.ShouldBe(0),
            () => prepare.Single(m => m.RepositoryId == first).Value.ShouldBe(2m),
            () => prepare.Single(m => m.RepositoryId == first).Denominator.ShouldBe(2),
            () => prepare.Single(m => m.RepositoryId == second).Value.ShouldBe(8m));
    }

    [Fact]
    public async Task TheDependencyScanCountsOnlyTheRunsThatScanned()
    {
        // Arrange
        await ScannedRunAsync(scanSeconds: 4);
        await ScannedRunAsync(scanSeconds: 6);
        await CompleteAsync(Active(WorkerRole.Review), T0);

        // Act
        WorkerRunMetrics metrics = await MetricsAsync();

        // Assert
        WorkerMetric p50 = Metric(metrics, WorkerMetricIds.DependencyScanP50);
        metrics.ShouldSatisfyAllConditions(
            () => p50.Value.ShouldBe(4m),
            () => p50.Denominator.ShouldBe(2),
            () => p50.UnknownCount.ShouldBe(0),
            () => Metric(metrics, WorkerMetricIds.DependencyScanP90).Value.ShouldBe(6m));
    }

    [Fact]
    public async Task AnEmptyWindowStillReturnsEachTotalAsUnknown()
    {
        // Act
        WorkerRunMetrics metrics = await MetricsAsync();

        // Assert
        WorkerMetricDefinition[] totals =
        [
            WorkerMetricIds.ClaimPhaseP50, WorkerMetricIds.ClaimPhaseP90, WorkerMetricIds.StartPhaseP50,
            WorkerMetricIds.StartPhaseP90, WorkerMetricIds.PublishPhaseP50, WorkerMetricIds.PublishPhaseP90,
            WorkerMetricIds.SettlePhaseP50, WorkerMetricIds.SettlePhaseP90, WorkerMetricIds.DependencyScanP50,
            WorkerMetricIds.DependencyScanP90, WorkerMetricIds.PrepareP90,
        ];
        totals.Select(total => Metric(metrics, total).Value).ShouldAllBe(value => value == null);
    }

    /// <summary>
    /// A run that went through every phase, each phase lasting <paramref name="phaseSeconds"/>. A run's times are the
    /// wall clock when it reached them, so the seeded run's times are set on its row.
    /// </summary>
    private async Task<CompletedRun> PublishedRunAsync(int phaseSeconds)
    {
        TimeSpan phase = TimeSpan.FromSeconds(phaseSeconds);
        StartingRun starting = Starting(context: new DispatchContext.Fresh("feat/1-test-issue"));
        starting.BeginStartAttempt(T0);
        PublishingRun publishing = starting
            .Activate(ContainerId.From("container-test"), BranchName.From("feat/1-test-issue"), MonitoredRepositoryId.New())
            .BeginPublishing(new RunExit(0, OomKilled: false, RunStopReason.Exited, T0), "log", RunVerdict.Done([]), null);
        publishing.RecordPublished(new PublishResult.NothingToPublish(), T0);
        CompletedRun completed = publishing.Complete(0, BranchName.From("feat/1-test-issue"), pullRequestUrl: null);

        DateTimeOffset created = T0;
        return await SeedTimedAsync(completed, new Dictionary<string, DateTimeOffset>
        {
            [nameof(WorkerRun.CreatedAt)] = created,
            [nameof(WorkerRun.StartAttemptedAt)] = created + phase,
            [nameof(CompletedRun.StartedAt)] = created + (2 * phase),
            [nameof(CompletedRun.ExitedAt)] = created + (3 * phase),
            [nameof(CompletedRun.PublishedAt)] = created + (4 * phase),
            [nameof(CompletedRun.CompletedAt)] = created + (5 * phase),
        });
    }

    private async Task<CompletedRun> UnbranchedRunAsync(WorkerRole role, int agentSeconds)
    {
        StartingRun starting = Starting(role, context: new DispatchContext.Triage());
        starting.BeginStartAttempt(T0);
        CompletedRun completed = starting
            .Activate(ContainerId.From("container-test"), branchName: null, MonitoredRepositoryId.New())
            .Complete(0, branchName: null, pullRequestUrl: null);

        DateTimeOffset ended = T0.AddSeconds(agentSeconds);
        return await SeedTimedAsync(completed, new Dictionary<string, DateTimeOffset>
        {
            [nameof(CompletedRun.StartedAt)] = T0,
            [nameof(CompletedRun.ExitedAt)] = ended,
            [nameof(CompletedRun.CompletedAt)] = ended,
        });
    }

    private Task<CompletedRun> PreparedRunAsync(int prepareSeconds, MonitoredRepositoryId? repositoryId)
    {
        StartingRun starting = Starting();
        starting.RecordPrepareDuration(TimeSpan.FromSeconds(prepareSeconds));
        if (repositoryId is { } prepared)
        {
            starting.RecordPreparedBase(Base, prepared);
        }

        return CompleteAsync(starting.Activate(ContainerId.From("container-test"), null, MonitoredRepositoryId.New()), T0);
    }

    private Task<CompletedRun> ScannedRunAsync(int scanSeconds)
    {
        StartingRun starting = Starting(WorkerRole.Review);
        starting.RecordDependencyScanDuration(TimeSpan.FromSeconds(scanSeconds));
        return CompleteAsync(starting.Activate(ContainerId.From("container-test"), null, MonitoredRepositoryId.New()), T0);
    }

    private Task<CompletedRun> ReviewAsync()
    {
        StartingRun starting = Starting(WorkerRole.Review);
        starting.RecordSuppliedReviewFacts(Facts());
        ActiveRun active = starting.Activate(ContainerId.From("container-review"), branchName: null, MonitoredRepositoryId.New());
        RecordedReviewVerdict recorded = ReviewVerdict.TryParse(Verdict(new JsonArray(), []))
            .ShouldNotBeNull()
            .CheckAgainst(Facts(), PrincipleIds)
            .ToRecorded();
        return CompleteAsync(active, T0, reviewVerdict: recorded);
    }

    private async Task<CompletedRun> SeedTimedAsync(CompletedRun run, Dictionary<string, DateTimeOffset> times)
    {
        Db.Set<WorkerRun>().Add(run);
        await Db.SaveChangesAsync(Ct);
        foreach ((string property, DateTimeOffset at) in times)
        {
            Db.Entry(run).Property(property).CurrentValue = at;
        }

        await Db.SaveChangesAsync(Ct);
        Db.ChangeTracker.Clear();
        return run;
    }
}
