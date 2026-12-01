using Foundry.Modules.Improvement.Domain.Packet;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Workers.Contracts;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Improvement.Features.MetricsPacketBuilderTests;

public sealed class NewMarker : MetricsPacketBuilderFixture
{
    private static readonly DateTimeOffset PreviousAuditStart = Now.AddDays(-7);

    [Fact]
    public async Task WhenNoPreviousAuditExists_NoEntryIsNew()
    {
        // Arrange
        WorkerRunId run = WorkerRunId.New();
        Runs.SetRunEndTime(run.Value, Now.AddDays(-1));
        Workers.Metrics.Add(new WorkerMetric(WorkerMetricIds.Friction("tooling"), 1m, 1, [run]));

        // Act
        MetricsPacket packet = await BuildAsync(previousAuditStartedAt: null);

        // Assert
        packet.Entries.ShouldAllBe(e => !e.IsNew);
    }

    [Fact]
    public async Task WhenARunEndedAfterThePreviousAuditStarted_ItsEntryIsNew()
    {
        // Arrange
        WorkerRunId run = WorkerRunId.New();
        Runs.SetRunEndTime(run.Value, PreviousAuditStart.AddMinutes(1));
        Workers.Metrics.Add(new WorkerMetric(WorkerMetricIds.Friction("tooling"), 1m, 1, [run]));

        // Act
        MetricsPacket packet = await BuildAsync(previousAuditStartedAt: PreviousAuditStart);

        // Assert
        Entry(packet, "workers.friction.tooling").IsNew.ShouldBeTrue();
    }

    [Fact]
    public async Task WhenEveryRunEndedBeforeThePreviousAuditStarted_ItsEntryIsNotNew()
    {
        // Arrange
        WorkerRunId run = WorkerRunId.New();
        Runs.SetRunEndTime(run.Value, PreviousAuditStart.AddMinutes(-1));
        Workers.Metrics.Add(new WorkerMetric(WorkerMetricIds.Friction("tooling"), 1m, 1, [run]));

        // Act
        MetricsPacket packet = await BuildAsync(previousAuditStartedAt: PreviousAuditStart);

        // Assert
        Entry(packet, "workers.friction.tooling").IsNew.ShouldBeFalse();
    }

    [Fact]
    public async Task WhenAnIssueCompletedAfterThePreviousAuditStarted_ItsEntryIsNew()
    {
        // Arrange
        IssueId issue = IssueId.New();
        Issues.Completed.Add((issue, PreviousAuditStart.AddHours(1)));
        Issues.Metrics.Add(new IssueMetric(IssueMetricIds.DemandingWithoutRevision, 1m, 1, [issue]));

        // Act
        MetricsPacket packet = await BuildAsync(previousAuditStartedAt: PreviousAuditStart);

        // Assert
        Entry(packet, "issues.demand.demanding_without_revision").IsNew.ShouldBeTrue();
    }

    [Fact]
    public async Task WhenAnIssueCompletedBeforeThePreviousAuditStarted_ItsEntryIsNotNew()
    {
        // Arrange
        IssueId issue = IssueId.New();
        Issues.Completed.Add((issue, PreviousAuditStart.AddHours(-1)));
        Issues.Metrics.Add(new IssueMetric(IssueMetricIds.DemandingWithoutRevision, 1m, 1, [issue]));

        // Act
        MetricsPacket packet = await BuildAsync(previousAuditStartedAt: PreviousAuditStart);

        // Assert
        Entry(packet, "issues.demand.demanding_without_revision").IsNew.ShouldBeFalse();
    }
}
