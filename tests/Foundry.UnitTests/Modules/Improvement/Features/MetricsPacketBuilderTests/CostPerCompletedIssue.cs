using Foundry.Modules.Improvement.Domain.Packet;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Workers.Contracts;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Improvement.Features.MetricsPacketBuilderTests;

public sealed class CostPerCompletedIssue : MetricsPacketBuilderFixture
{
    private const string Id = "improvement.cost_per_completed_issue";

    [Fact]
    public async Task WhenIssuesCompleted_DividesTheirKnownSpendByTheIssuesWithAKnownCost()
    {
        // Arrange
        IssueId cheap = Completed(Now.AddDays(-3), spend: 2.00m);
        IssueId dear = Completed(Now.AddDays(-2), spend: 4.50m);
        IssueId partlyUnknown = Completed(Now.AddDays(-1), spend: 1.00m, unknownRuns: 1);
        IssueId noRunInWindow = IssueId.New();
        Issues.Completed.Add((noRunInWindow, Now.AddHours(-1)));
        Workers.Metrics.Add(new WorkerMetric(WorkerMetricIds.SpendByIssue, 9m, 1, [], Guid.NewGuid()));

        // Act
        MetricsPacket packet = await BuildAsync();

        // Assert
        MetricEntry entry = Entry(packet, Id);
        entry.Value.ShouldBe(6.50m);
        entry.Denominator.ShouldBe(2m);
        entry.UnknownCount.ShouldBe(2);
        entry.IssueIds.ShouldBe([noRunInWindow.Value, partlyUnknown.Value, dear.Value, cheap.Value]);
        entry.NoData.ShouldBeFalse();
    }

    [Fact]
    public async Task WhenNoCompletedIssueHasAKnownCost_ReportsTheCostAsUnknown()
    {
        // Arrange
        Completed(Now.AddDays(-1), spend: null, unknownRuns: 2);

        // Act
        MetricsPacket packet = await BuildAsync();

        // Assert
        MetricEntry entry = Entry(packet, Id);
        entry.Value.ShouldBeNull();
        entry.Denominator.ShouldBe(0m);
        entry.UnknownCount.ShouldBe(1);
        entry.NoData.ShouldBeFalse();
    }

    [Fact]
    public async Task WhenNoIssueCompleted_IsZeroOverZeroAndMarkedNoData()
    {
        // Act
        MetricsPacket packet = await BuildAsync();

        // Assert
        MetricEntry entry = Entry(packet, Id);
        (entry.Value, entry.Denominator, entry.NoData).ShouldBe((0m, 0m, true));
    }

    private IssueId Completed(DateTimeOffset at, decimal? spend, int unknownRuns = 0)
    {
        IssueId issueId = IssueId.New();
        Issues.Completed.Add((issueId, at));
        Workers.Metrics.Add(new WorkerMetric(WorkerMetricIds.SpendByIssue, spend, 1, [], issueId.Value, unknownRuns));
        return issueId;
    }
}
