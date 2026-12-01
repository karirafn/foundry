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

public sealed class ReviewFindings : WorkerMetricsQueriesFixture
{
    [Fact]
    public async Task FindingsAreCountedByCategoryPrincipleAndSeverityOverTheReviewsWithAVerdict()
    {
        // Arrange
        await ReviewAsync(Recorded(
            [
                Finding("correctness"),
                Finding("design", rule: new JsonObject { ["principle"] = "design.1" }),
                Finding("correctness", severity: "advisory"),
            ],
            new() { ["correctness"] = "findings", ["design"] = "findings" }));
        await ReviewAsync(Recorded([], []));
        await FailAsync(Active(WorkerRole.Review), T0);

        // Act
        WorkerRunMetrics metrics = await MetricsAsync();

        // Assert
        WorkerMetricDefinition[] definitions =
        [
            WorkerMetricIds.ReviewFindingsByCategory("correctness"),
            WorkerMetricIds.ReviewFindingsByCategory("design"),
            WorkerMetricIds.ReviewFindingsByCategory("security"),
            WorkerMetricIds.ReviewFindingsByPrinciple("design.1"),
            WorkerMetricIds.ReviewFindingsByPrinciple(WorkerMetricIds.NoPrincipleKey),
            WorkerMetricIds.ReviewFindingsBySeverity("blocking"),
            WorkerMetricIds.ReviewFindingsBySeverity("advisory"),
        ];
        definitions.Select(definition => Metric(metrics, definition))
            .Select(metric => (metric.Value, metric.Denominator))
            .ShouldBe([(2m, 2), (1m, 2), (0m, 2), (1m, 2), (2m, 2), (2m, 2), (1m, 2)]);
    }

    [Fact]
    public async Task OutcomesAreCountedOverTheReviewsWithAVerdict()
    {
        // Arrange
        CompletedRun requested = await ReviewAsync(Recorded([Finding("correctness")], new() { ["correctness"] = "findings" }));
        await ReviewAsync(Recorded([], []));
        await ReviewAsync(Recorded([], []));

        // Act
        WorkerRunMetrics metrics = await MetricsAsync();

        // Assert
        WorkerMetric changesRequested = Metric(metrics, WorkerMetricIds.ReviewOutcomes("changes_requested"));
        WorkerMetric approved = Metric(metrics, WorkerMetricIds.ReviewOutcomes("approved"));
        changesRequested.ShouldSatisfyAllConditions(
            () => (changesRequested.Value, changesRequested.Denominator, changesRequested.RunIds.Single()).ShouldBe((1m, 3, requested.Id)),
            () => approved.Value.ShouldBe(2m),
            () => Metric(metrics, WorkerMetricIds.ReviewOutcomes("approved_for_person")).Value.ShouldBe(0m));
    }

    [Fact]
    public async Task ACarriedApprovalIsNotCountedAgain()
    {
        // Arrange
        CompletedRun original = await ReviewAsync(Recorded([], []));
        StartingRun next = Starting(WorkerRole.Review);
        next.RecordSuppliedReviewFacts(Facts());
        await CompleteCarriedAsync(next, original.ReviewVerdict!.CarryTo("fedcba9876543210fedcba9876543210fedcba98", original.Id), T0.AddHours(1));

        // Act
        WorkerRunMetrics metrics = await MetricsAsync();

        // Assert
        WorkerMetric approved = Metric(metrics, WorkerMetricIds.ReviewOutcomes("approved"));
        (approved.Value, approved.Denominator).ShouldBe((1m, 1));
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
