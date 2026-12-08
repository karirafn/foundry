using Foundry.Modules.Improvement.Domain.Packet;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;

namespace Foundry.Modules.Improvement.Features.Packet.ReadyWait;

/// <summary>
/// Splits each ready stay (Issues) into the time a pause that applies to its repository held dispatch (Workers'
/// pause intervals, matched by Monitoring's repository host and Package Source declaration) and the rest, and reports
/// p50 and p90 of each per queue (ADR 0132).
/// </summary>
internal static class ReadyWaitComposer
{
    private static readonly int[] Percentiles = [50, 90];

    /// <param name="to">The window's end, where an interval still open is treated as ending.</param>
    public static IReadOnlyList<MetricEntry> Compose(
        DateTimeOffset to,
        IReadOnlyList<ReadyStay> stays,
        DispatchPauseHistory pauses,
        IReadOnlyList<RepositoryWaitFacts> repositories)
    {
        Dictionary<MonitoredRepositoryId, RepositoryWaitFacts> factsById = repositories.ToDictionary(r => r.MonitoredRepositoryId);
        List<MetricEntry> entries = [];

        foreach (ReadyQueue queue in Enum.GetValues<ReadyQueue>())
        {
            List<ReadyStay> queued = [.. stays.Where(s => s.Queue == queue)];
            List<(ReadyStay Stay, TimeSpan Paused)> counted = [];

            foreach (ReadyStay stay in queued)
            {
                if (stay.StartedAt < pauses.IntervalsRecordedSince
                    || !factsById.TryGetValue(stay.MonitoredRepositoryId, out RepositoryWaitFacts? facts))
                {
                    continue;
                }

                counted.Add((stay, PausedTime(stay, pauses.Intervals.Where(i => Applies(i, facts)), to)));
            }

            int unknown = queued.Count - counted.Count;
            List<Guid> issueIds =
            [
                .. counted
                    .OrderByDescending(c => c.Stay.StartedAt)
                    .Select(c => c.Stay.IssueId.Value)
                    .Distinct()
                    .Take(MetricEntry.MaxIssueIds),
            ];
            List<decimal> paused = [.. counted.Select(c => Seconds(c.Paused)).Order()];
            List<decimal> unpaused = [.. counted.Select(c => Seconds(c.Stay.ClaimedAt - c.Stay.StartedAt - c.Paused)).Order()];

            foreach ((bool isPaused, List<decimal> seconds) in new[] { (true, paused), (false, unpaused) })
            {
                foreach (int percentile in Percentiles)
                {
                    PacketEntryDefinition definition = ImprovementMetricIds.ReadyWait(isPaused, percentile, queue);
                    entries.Add(MetricsPacketBuilder.Entry(
                        definition.Id,
                        definition.Family,
                        NearestRank(seconds, percentile),
                        counted.Count,
                        issueIds: issueIds,
                        unknownCount: unknown,
                        direction: definition.Direction));
                }
            }
        }

        return entries;
    }

    /// <summary>Whether <paramref name="interval"/> held dispatch for the repository <paramref name="facts"/> describes.</summary>
    private static bool Applies(PauseInterval interval, RepositoryWaitFacts facts) => interval.Reason switch
    {
        PauseIntervalReason.Operator or PauseIntervalReason.UsageLimit => true,
        PauseIntervalReason.Host => string.Equals(interval.Host, facts.Host.Trim(), StringComparison.OrdinalIgnoreCase),
        PauseIntervalReason.PackageProxy => facts.DeclaresPackageSources,
        _ => throw new ArgumentOutOfRangeException(nameof(interval), interval.Reason, "Unknown pause interval reason."),
    };

    /// <summary>The length of the union of <paramref name="intervals"/> clipped to the stay, so overlaps count once.</summary>
    private static TimeSpan PausedTime(ReadyStay stay, IEnumerable<PauseInterval> intervals, DateTimeOffset to)
    {
        List<(DateTimeOffset Start, DateTimeOffset End)> clipped =
        [
            .. intervals
                .Select(i => (
                    Start: Max(i.StartedAt, stay.StartedAt),
                    End: Min(i.EndedAt ?? to, stay.ClaimedAt)))
                .Where(i => i.End > i.Start)
                .OrderBy(i => i.Start),
        ];

        TimeSpan total = TimeSpan.Zero;
        DateTimeOffset? runStart = null;
        DateTimeOffset runEnd = default;

        foreach ((DateTimeOffset start, DateTimeOffset end) in clipped)
        {
            if (runStart is not null && start <= runEnd)
            {
                runEnd = Max(runEnd, end);
                continue;
            }

            if (runStart is { } previous)
            {
                total += runEnd - previous;
            }

            runStart = start;
            runEnd = end;
        }

        return runStart is { } last ? total + (runEnd - last) : total;
    }

    private static decimal Seconds(TimeSpan span) => (decimal)span.TotalSeconds;

    private static decimal? NearestRank(List<decimal> sorted, int percentile) =>
        sorted.Count == 0 ? null : sorted[(int)Math.Ceiling(percentile / 100m * sorted.Count) - 1];

    private static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;

    private static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a < b ? a : b;
}
