using Foundry.Modules.Improvement.Domain.Packet;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Shared;

namespace Foundry.Modules.Improvement.Features.Packet.Flow;

/// <summary>
/// Measures an issue's flow from its detection to its start and from its start to its completion (Issues), leaving out
/// downtime (Workers' Host Sessions), and splits the completed issues by outcome (ADR 0132).
/// </summary>
internal static class FlowComposer
{
    private static readonly int[] Percentiles = [50, 90];

    /// <param name="downtime">Downtime reaching back to the earliest detection or start among <paramref name="issues"/>.</param>
    public static IReadOnlyList<MetricEntry> Compose(
        DateTimeOffset from,
        DateTimeOffset to,
        IReadOnlyList<IssueFlowFacts> issues,
        DowntimeHistory downtime)
    {
        List<TimeRange> down = [.. downtime.Intervals.Select(i => new TimeRange(i.StartedAt, i.EndedAt))];

        List<IssueFlowFacts> started = [.. issues.Where(i => i.StartedAt is { } at && at >= from && at < to)];
        List<IssueFlowFacts> completed =
            [.. issues.Where(i => i.Completion is { } completion && completion.CompletedAt >= from && completion.CompletedAt < to)];

        List<Span> detectionToStart =
        [
            .. started
                .Where(i => !i.DetectedBeforeTransitionLog && i.DetectedAt >= downtime.SessionsRecordedSince)
                .Select(i => new Span(i.IssueId, i.DetectedAt, i.StartedAt!.Value)),
        ];
        List<Span> startToFinish =
        [
            .. completed
                .Where(i => i.StartedAt is { } at && at >= downtime.SessionsRecordedSince)
                .Select(i => new Span(i.IssueId, i.StartedAt!.Value, i.Completion!.CompletedAt)),
        ];

        return
        [
            .. Percentiles.Select(p => Percentile(ImprovementMetricIds.DetectionToClaim(p), p, detectionToStart, started.Count, down)),
            .. Percentiles.Select(p => Percentile(ImprovementMetricIds.StartToFinish(p), p, startToFinish, completed.Count, down)),
            ByOutcome(merged: true, completed),
            ByOutcome(merged: false, completed),
        ];
    }

    private static MetricEntry Percentile(
        PacketEntryDefinition definition,
        int percentile,
        IReadOnlyList<Span> spans,
        int population,
        IReadOnlyList<TimeRange> down)
    {
        List<decimal> seconds = [.. spans.Select(s => RunningSeconds(s, down)).Order()];

        return MetricsPacketBuilder.Entry(
            definition.Id,
            definition.Family,
            seconds.Count == 0 ? null : seconds[(int)Math.Ceiling(percentile / 100m * seconds.Count) - 1],
            seconds.Count,
            issueIds: NewestFirst(spans.Select(s => (s.IssueId, s.End))),
            unknownCount: population - spans.Count,
            direction: definition.Direction);
    }

    private static MetricEntry ByOutcome(bool merged, List<IssueFlowFacts> completed)
    {
        PacketEntryDefinition definition = ImprovementMetricIds.CompletedByOutcome(merged);
        List<IssueFlowFacts> matching = [.. completed.Where(i => i.Completion!.PullRequestMerged == merged)];

        return MetricsPacketBuilder.Entry(
            definition.Id,
            definition.Family,
            matching.Count,
            denominator: null,
            issueIds: NewestFirst(matching.Select(i => (i.IssueId, i.Completion!.CompletedAt))),
            noData: completed.Count == 0,
            direction: definition.Direction);
    }

    /// <summary>The span's length less the downtime inside it.</summary>
    private static decimal RunningSeconds(Span span, IReadOnlyList<TimeRange> down)
    {
        // A start recorded before the detection measures as zero rather than as a negative wait.
        TimeRange range = new(span.Start, span.End > span.Start ? span.End : span.Start);
        return (decimal)(range.Length - TimeRange.UnionLength(down, range)).TotalSeconds;
    }

    private static List<Guid> NewestFirst(IEnumerable<(IssueId IssueId, DateTimeOffset At)> occurrences) =>
        [.. occurrences.OrderByDescending(o => o.At).Select(o => o.IssueId.Value).Take(MetricEntry.MaxIssueIds)];

    private sealed record Span(IssueId IssueId, DateTimeOffset Start, DateTimeOffset End);
}
