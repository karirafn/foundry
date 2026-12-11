using Foundry.Modules.Improvement.Domain.Packet;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Settings.Domain.Entities;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Shared;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Improvement.Features.MetricsPacketBuilderTests;

public sealed class Flow : MetricsPacketBuilderFixture
{
    [Fact]
    public async Task DowntimeIsReadBackToTheEarliestDetectionAFlowFigureMeasures()
    {
        // Arrange
        DateTimeOffset detected = WindowStart.AddDays(-5);
        Issues.Flow.Add(new IssueFlowFacts(IssueId.New(), detected, Now.AddHours(-1), Completion: null, DetectedBeforeTransitionLog: false));
        Workers.Downtime.Add(new DowntimeInterval(detected.AddHours(1), detected.AddHours(3)));

        // Act
        MetricsPacket packet = await BuildAsync();

        // Assert
        Entry(packet, "issues.detection_to_claim.p50").Value
            .ShouldBe((decimal)(Now.AddHours(-1) - detected - TimeSpan.FromHours(2)).TotalSeconds);
    }

    [Fact]
    public async Task ThePacketHoldsTheFlowFiguresTheSlotUseAndTheCompletedOutcomes()
    {
        // Arrange
        Issues.Flow.Add(new IssueFlowFacts(
            IssueId.New(),
            Now.AddHours(-3),
            Now.AddHours(-2),
            new IssueCompletion(Now.AddHours(-1), PullRequestMerged: true),
            DetectedBeforeTransitionLog: false));

        // Act
        MetricsPacket packet = await BuildAsync();

        // Assert
        packet.ShouldSatisfyAllConditions(
            () => Entry(packet, "issues.start_to_finish.p90").Value.ShouldBe(3600m),
            () => Entry(packet, "issues.completed.by_outcome.merged").Value.ShouldBe(1m),
            () => Entry(packet, "workers.slot_use").NoData.ShouldBeTrue());
    }

    [Fact]
    public async Task SlotUseSetsTheHeldHoursAgainstTheMaxConcurrentSettingOverTheRunningHours()
    {
        // Arrange
        DateTimeOffset from = WorkerMetricIds.ContainerTimesRecordedSince;
        Workers.SlotSpans.Add(new SlotSpan(Guid.NewGuid(), from, from.AddHours(1)));

        // Act
        Result<MetricEntry> result =
            await RecomputeAsync("workers.slot_use", from, from.AddHours(2));

        // Assert
        MetricEntry entry = result
            .ShouldBeOfType<Result<MetricEntry>.Success>().Value;
        (entry.Value, entry.Denominator).ShouldBe((1m, 2m * GlobalSettings.DefaultMaxConcurrent));
    }

    [Fact]
    public async Task ASourceFigureMarkedNoDataKeepsTheMarkInThePacket()
    {
        // Arrange
        Workers.Metrics.Add(new WorkerMetric(WorkerMetricIds.StartPhaseP50, 12m, 3, [], noData: true));

        // Act
        MetricsPacket packet = await BuildAsync();

        // Assert
        Entry(packet, WorkerMetricIds.StartPhaseP50.Id).NoData.ShouldBeTrue();
    }
}
