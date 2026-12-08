using Foundry.Modules.Improvement.Domain.Packet;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared.Infrastructure.Outbox;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Improvement.Features.MetricsPacketBuilderTests;

public sealed class Truncation : MetricsPacketBuilderFixture
{
    private const int LongListSize = 2000;

    [Fact]
    public async Task WhenThePacketWouldExceed160KB_StaysWithinItAndMarksTheCutListTruncated()
    {
        // Arrange
        AddLongFailureList();

        // Act
        MetricsPacket packet = await BuildAsync();

        // Assert
        packet.ToJson().Length.ShouldBeLessThanOrEqualTo(160 * 1024);
        TruncatedList cut = packet.TruncatedLists.ShouldHaveSingleItem();
        cut.Prefix.ShouldBe("workers.failures.implement");
        cut.DroppedCount.ShouldBe(LongListSize - packet.Entries.Count(e => e.Id.Value.StartsWith("workers.failures.implement.", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task WhenAListIsCut_KeepsItsHighestValueRows()
    {
        // Arrange
        AddLongFailureList();

        // Act
        MetricsPacket packet = await BuildAsync();

        // Assert
        List<decimal> kept = [.. packet.Entries
            .Where(e => e.Id.Value.StartsWith("workers.failures.implement.", StringComparison.Ordinal))
            .Select(e => e.Value!.Value)
            .Order()];
        kept.ShouldBe([.. Enumerable.Range(LongListSize - kept.Count + 1, kept.Count).Select(v => (decimal)v)]);
    }

    [Fact]
    public async Task WhenAListIsCut_DropsUnknownValuesFirst()
    {
        // Arrange
        AddLongFailureList();
        Workers.Metrics.Add(new WorkerMetric(WorkerMetricIds.Failures("implement", "unknown_value"), null, LongListSize, [], unknownCount: 1));

        // Act
        MetricsPacket packet = await BuildAsync();

        // Assert
        packet.Entries.ShouldNotContain(e => e.Id.Value == "workers.failures.implement.unknown_value");
        packet.Entries.ShouldContain(e => e.Id.Value == $"workers.failures.implement.category_{LongListSize}");
    }

    [Fact]
    public async Task WhenAListIsCut_KeepsTotalsNeverUsedListsAndShorterLists()
    {
        // Arrange
        AddLongFailureList();
        Workers.Metrics.Add(new WorkerMetric(WorkerMetricIds.Friction("tooling"), 1m, 4, []));
        Workers.NeverUsed.Add(new WorkerNeverUsedTokens(WorkerMetricIds.NeverUsedFailureCategoriesEver, ["oom"], 12));

        // Act
        MetricsPacket packet = await BuildAsync();

        // Assert
        string[] kept =
        [
            "workers.friction.tooling",
            "workers.never_used.failure_categories.ever",
            "settings.never_used.at_default",
            "improvement.cost_per_completed_issue",
            "monitoring.missed_webhook_changes.checks",
        ];
        foreach (string id in kept)
        {
            packet.Entries.ShouldContain(e => e.Id.Value == id, id);
        }
    }

    [Fact]
    public async Task WhenAListIsCut_KeepsEveryOutboxDeadLetterEntryEvenWhenTheirListIsTheLongest()
    {
        // Arrange
        AddLongFailureList();
        const int deadLetterTypes = 1000;
        for (int type = 1; type <= deadLetterTypes; type++)
        {
            DeadLetters.Counts.Add(new OutboxDeadLetterCount($"Foundry.Events.Event{type}", 1));
        }

        // Act
        MetricsPacket packet = await BuildAsync();

        // Assert
        packet.TruncatedLists.ShouldNotContain(t => t.Prefix.StartsWith("improvement.outbox_dead_letters", StringComparison.Ordinal));
        packet.Entries.Count(e => e.Id.Value.StartsWith("improvement.outbox_dead_letters.by_type.", StringComparison.Ordinal))
            .ShouldBe(deadLetterTypes);
        packet.Entries.ShouldContain(e => e.Id.Value == "improvement.outbox_dead_letters");
    }

    [Fact]
    public async Task WhenThePacketFitsIn160KB_CutsNothing()
    {
        // Arrange
        Workers.Metrics.Add(new WorkerMetric(WorkerMetricIds.Failures("implement", "timeout"), 1m, 4, []));

        // Act
        MetricsPacket packet = await BuildAsync();

        // Assert
        packet.TruncatedLists.ShouldBeEmpty();
        packet.Entries.ShouldContain(e => e.Id.Value == "workers.failures.implement.timeout");
    }

    private void AddLongFailureList()
    {
        for (int value = 1; value <= LongListSize; value++)
        {
            Workers.Metrics.Add(new WorkerMetric(
                WorkerMetricIds.Failures("implement", $"category_{value}"),
                value,
                LongListSize * 2,
                [WorkerRunId.New()]));
        }
    }
}
