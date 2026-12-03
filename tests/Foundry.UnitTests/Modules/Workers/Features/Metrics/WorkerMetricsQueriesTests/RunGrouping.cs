using System.Text.Json.Nodes;

using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Verdicts;

using Shouldly;

using Xunit;

using static Foundry.UnitTests.Modules.Workers.Features.Verdicts.ReviewVerdictTests.ReviewVerdictSamples;

namespace Foundry.UnitTests.Modules.Workers.Features.Metrics.WorkerMetricsQueriesTests;

public sealed class RunGrouping : WorkerMetricsQueriesFixture
{
    [Fact]
    public async Task ARunWhoseRoleHasNoDemandIsGroupedUnderNoneNotUnknown()
    {
        // Arrange
        await CompleteAsync(Active(WorkerRole.Review), T0, Summary(cost: 2m));
        await CompleteAsync(Active(WorkerRole.Triage), T0, Summary(cost: 1m));

        // Act
        WorkerRunMetrics metrics = await MetricsAsync();

        // Assert
        metrics.Metrics.Any(metric => metric.Id == WorkerMetricIds.Cost(WorkerRunDimension.Demand, WorkerMetricIds.UnknownKey).Id)
            .ShouldBeFalse();
        Metric(metrics, WorkerMetricIds.Cost(WorkerRunDimension.Demand, WorkerMetricIds.NoDemandKey)).Value.ShouldBe(3m);
    }

    [Theory]
    [InlineData("postmortem")]
    public async Task ARunWhoseRoleClaimsNoIssueIsGroupedUnderNoneKindNotUnknown(string role)
    {
        // Arrange
        await CompleteAsync(Active(WorkerRole.FromStored(role)), T0, Summary(cost: 2m));

        // Act
        WorkerRunMetrics metrics = await MetricsAsync();

        // Assert
        Metric(metrics, WorkerMetricIds.Cost(WorkerRunDimension.Kind, WorkerMetricIds.NoKindKey)).Value.ShouldBe(2m);
    }

    [Fact]
    public async Task AClaimingRunWithNoKindStaysUnknown()
    {
        // Arrange
        await CompleteAsync(Active(WorkerRole.Review), T0, Summary(cost: 2m));

        // Act
        WorkerRunMetrics metrics = await MetricsAsync();

        // Assert
        Metric(metrics, WorkerMetricIds.Cost(WorkerRunDimension.Kind, WorkerMetricIds.UnknownKey)).Value.ShouldBe(2m);
    }

    [Fact]
    public async Task ACostIsUnavailableForTheReasonDerivedFromTheRunsState()
    {
        // Arrange
        await CompleteAsync(Active(), T0);
        await CompleteAsync(Active(), T0, Summary());
        await FailAsync(Active(), T0);
        CompletedRun original = await ReviewAsync(Recorded([], []));
        StartingRun next = Starting(WorkerRole.Review);
        next.RecordSuppliedReviewFacts(Facts());
        await CompleteCarriedAsync(next, original.ReviewVerdict!.CarryTo("fedcba9876543210fedcba9876543210fedcba98", original.Id), T0.AddHours(1));

        // Act
        WorkerRunMetrics metrics = await MetricsAsync();

        // Assert
        string[] reasons = ["carried_approval", "no_result_summary", new FailureReason.NonZeroExit(1).CategoryToken];
        reasons.Select(reason => Metric(metrics, WorkerMetricIds.CostUnavailable(reason)).Value)
            .ShouldBe([1m, 2m, 1m]);
    }

    private Task<CompletedRun> ReviewAsync(RecordedReviewVerdict recorded)
    {
        StartingRun starting = Starting(WorkerRole.Review);
        starting.RecordSuppliedReviewFacts(Facts());
        ActiveRun active = starting.Activate(ContainerId.From("container-review"), branchName: null, MonitoredRepositoryId.New());
        return CompleteAsync(active, T0, reviewVerdict: recorded);
    }

    private static RecordedReviewVerdict Recorded(JsonArray findings, Dictionary<string, string> dimensionStatuses) =>
        ReviewVerdict.TryParse(Verdict(findings, dimensionStatuses))
            .ShouldNotBeNull()
            .CheckAgainst(Facts(), PrincipleIds)
            .ToRecorded();
}
