using Foundry.Modules.Improvement.Domain.Packet;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Shared;

namespace Foundry.Modules.Improvement.Features.Packet.Flow;

/// <summary>
/// Measures the Worker Slot hours the runs held (Workers' slot spans) against the slots available (Settings' Max
/// concurrent) over the hours Foundry was running (Workers' Host Sessions) (ADR 0132).
/// </summary>
internal static class SlotUseComposer
{
    public static MetricEntry Compose(
        DateTimeOffset from,
        DateTimeOffset to,
        SlotSpanHistory spans,
        DowntimeHistory downtime,
        int maxConcurrent)
    {
        PacketEntryDefinition definition = ImprovementMetricIds.SlotUse;
        DateTimeOffset measuredFrom = new[] { from, WorkerMetricIds.ContainerTimesRecordedSince, downtime.SessionsRecordedSince }.Max();

        if (measuredFrom >= to)
        {
            return NoData(definition, spans.MissingExitCount);
        }

        TimeRange measured = new(measuredFrom, to);
        List<TimeRange> down = [.. downtime.Intervals.Select(i => new TimeRange(i.StartedAt, i.EndedAt))];
        TimeSpan downLength = TimeRange.UnionLength(down, measured);
        TimeSpan running = measured.Length - downLength;

        if (running <= TimeSpan.Zero)
        {
            return NoData(definition, spans.MissingExitCount);
        }

        TimeSpan held = TimeSpan.Zero;
        List<SlotSpan> holding = [];
        foreach (SlotSpan span in spans.Spans)
        {
            TimeRange range = new(span.CreatedAt, span.ExitedAt > span.CreatedAt ? span.ExitedAt : span.CreatedAt);
            TimeSpan heldWhileRunning = TimeRange.UnionLength([range, .. down], measured) - downLength;
            if (heldWhileRunning > TimeSpan.Zero)
            {
                held += heldWhileRunning;
                holding.Add(span);
            }
        }

        return MetricsPacketBuilder.Entry(
            definition.Id,
            definition.Family,
            Hours(held),
            maxConcurrent * Hours(running),
            runIds: [.. holding.OrderByDescending(s => s.ExitedAt).Select(s => s.RunId).Take(MetricEntry.MaxRunIds)],
            unknownCount: spans.MissingExitCount,
            direction: definition.Direction);
    }

    private static MetricEntry NoData(PacketEntryDefinition definition, int unknownCount) =>
        MetricsPacketBuilder.Entry(
            definition.Id,
            definition.Family,
            value: null,
            denominator: null,
            unknownCount: unknownCount,
            noData: true,
            direction: definition.Direction);

    private static decimal Hours(TimeSpan span) => (decimal)span.TotalHours;
}
