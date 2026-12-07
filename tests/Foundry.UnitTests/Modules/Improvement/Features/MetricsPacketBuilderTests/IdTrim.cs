using Foundry.Modules.Improvement.Domain.Packet;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Improvement.Features.MetricsPacketBuilderTests;

public sealed class IdTrim : MetricsPacketBuilderFixture
{
    [Fact]
    public async Task WhenASourceGivesMoreThan5RunIds_TheEntryKeepsThe5Newest()
    {
        // Arrange
        List<WorkerRunId> newestFirst = [.. Enumerable.Range(0, 8).Select(_ => WorkerRunId.New())];
        Workers.Metrics.Add(new WorkerMetric(WorkerMetricIds.Friction("tooling"), 8m, 8, newestFirst));

        // Act
        MetricsPacket packet = await BuildAsync();

        // Assert
        Entry(packet, "workers.friction.tooling").RunIds.ShouldBe([.. newestFirst.Take(5).Select(r => r.Value)]);
    }

    [Fact]
    public async Task WhenASourceGivesMoreThan5IssueIds_TheEntryKeepsThe5Newest()
    {
        // Arrange
        List<IssueId> newestFirst = [.. Enumerable.Range(0, 8).Select(_ => IssueId.New())];
        Issues.Metrics.Add(new IssueMetric(IssueMetricIds.FlakyChecks, 8m, 8, newestFirst));

        // Act
        MetricsPacket packet = await BuildAsync();

        // Assert
        Entry(packet, "issues.flaky_checks").IssueIds.ShouldBe([.. newestFirst.Take(5).Select(i => i.Value)]);
    }

    [Fact]
    public async Task WhenOnlyARunBeyondThe5NewestEndedAfterThePreviousAudit_TheEntryIsStillNew()
    {
        // Arrange
        DateTimeOffset previousAuditStart = Now.AddDays(-7);
        List<WorkerRunId> runs = [.. Enumerable.Range(0, 6).Select(_ => WorkerRunId.New())];
        foreach (WorkerRunId run in runs.Take(5))
        {
            Runs.SetRunEndTime(run.Value, previousAuditStart.AddDays(-1));
        }

        Runs.SetRunEndTime(runs[5].Value, previousAuditStart.AddMinutes(1));
        Workers.Metrics.Add(new WorkerMetric(WorkerMetricIds.Friction("tooling"), 6m, 6, runs));

        // Act
        MetricsPacket packet = await BuildAsync(previousAuditStartedAt: previousAuditStart);

        // Assert
        MetricEntry entry = Entry(packet, "workers.friction.tooling");
        (entry.IsNew, entry.RunIds.Count).ShouldBe((true, 5));
    }

    [Fact]
    public async Task WhenRecomputed_AnEntryKeepsEveryRunIdItsSourceGave()
    {
        // Arrange
        List<WorkerRunId> newestFirst = [.. Enumerable.Range(0, 8).Select(_ => WorkerRunId.New())];
        Workers.Metrics.Add(new WorkerMetric(WorkerMetricIds.Friction("tooling"), 8m, 8, newestFirst));

        // Act
        Result<MetricEntry> recomputed = await RecomputeAsync("workers.friction.tooling", WindowStart, Now);

        // Assert
        recomputed.ShouldBeOfType<Result<MetricEntry>.Success>().Value.RunIds.Count.ShouldBe(8);
    }
}
