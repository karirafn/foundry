using Foundry.Modules.Improvement.Domain.Snapshots;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Improvement.Features.Packet;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Shared;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Improvement.Features.Snapshots;

/// <summary>
/// Stores the Metric Snapshot of every finished bucket that has none, oldest first, and records the point-in-time
/// entries as observed now, so a bucket that closes later stores what was seen inside it.
/// </summary>
internal sealed class MetricSnapshotFiller(
    MetricsPacketBuilder builder,
    IIssueMetricsQueries issueMetrics,
    IWorkerMetricsQueries workerMetrics,
    DbContext dbContext,
    ILogger<MetricSnapshotFiller> log)
{
    /// <summary>
    /// The window an observation is computed over; point-in-time entries ignore it, so any window that ends now will do.
    /// </summary>
    private static readonly TimeSpan ObservationWindow = TimeSpan.FromHours(1);

    private static readonly BucketKind[] Kinds = [BucketKind.Day, BucketKind.Week];

    /// <summary>Records every point-in-time entry as computed at <paramref name="now"/>.</summary>
    public async Task ObserveAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        IReadOnlyList<MetricEntry> entries = await ComputeAsync(now - ObservationWindow, now, cancellationToken);

        foreach (MetricEntry entry in entries.Where(e => PointInTimeEntries.Contains(e.Id.Value)))
        {
            bool seen = await dbContext.Set<MetricObservation>()
                .AnyAsync(o => o.EntryId == entry.Id.Value && o.ObservedAt == now, cancellationToken);

            if (!seen)
            {
                dbContext.Set<MetricObservation>().Add(MetricObservation.Of(entry, now));
            }
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        dbContext.ChangeTracker.Clear();
    }

    /// <summary>
    /// Fills every finished day and week since the earliest source row that has no snapshot, oldest first, each whole
    /// or not at all, then deletes the observations no unfilled bucket can still need. Returns the buckets filled.
    /// </summary>
    public async Task<int> FillMissingAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        List<SnapshotBucket> missing = await MissingBucketsAsync(now, cancellationToken);
        List<SnapshotBucket> unfilled = [];
        int filled = 0;

        foreach (SnapshotBucket bucket in missing)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                await FillAsync(bucket, cancellationToken);
                filled++;
            }
#pragma warning disable CA1031 // One bucket that fails must not hold back the newer ones; it is retried on the next run.
            catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
            {
                dbContext.ChangeTracker.Clear();
                unfilled.Add(bucket);
                log.LogError(
                    ex,
                    "Metric snapshot of the {Kind} starting {Start:O} failed; it is retried on the next run.",
                    BucketKindTokens.Table.ToToken(bucket.Kind),
                    bucket.Start);
            }
        }

        await PruneObservationsAsync(now, unfilled, cancellationToken);

        return filled;
    }

    private async Task<List<SnapshotBucket>> MissingBucketsAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        List<DateTimeOffset> firsts = [];

        if (await issueMetrics.GetFirstTransitionAtAsync(cancellationToken) is { } firstTransition)
        {
            firsts.Add(firstTransition);
        }

        if (await workerMetrics.GetFirstRunCreatedAtAsync(cancellationToken) is { } firstRun)
        {
            firsts.Add(firstRun);
        }

        if (firsts.Count == 0)
        {
            return [];
        }

        DateTimeOffset first = firsts.Min();

        List<SnapshotBucket> missing = [];

        foreach (BucketKind kind in Kinds)
        {
            HashSet<DateTimeOffset> stored = [.. await dbContext.Set<MetricSnapshot>()
                .AsNoTracking()
                .Where(s => s.BucketKind == kind)
                .Select(s => s.BucketStart)
                .Distinct()
                .ToListAsync(cancellationToken)];

            missing.AddRange(SnapshotBucket.FinishedSince(kind, first, now).Where(b => !stored.Contains(b.Start)));
        }

        return [.. missing.OrderBy(b => b.Start).ThenBy(b => b.End)];
    }

    private async Task FillAsync(SnapshotBucket bucket, CancellationToken cancellationToken)
    {
        IReadOnlyList<MetricEntry> entries = await ComputeAsync(bucket.Start, bucket.End, cancellationToken);

        List<MetricObservation> observations = await dbContext.Set<MetricObservation>()
            .AsNoTracking()
            .Where(o => o.ObservedAt >= bucket.Start && o.ObservedAt < bucket.End)
            .ToListAsync(cancellationToken);
        Dictionary<string, MetricObservation> latest = observations
            .GroupBy(o => o.EntryId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.MaxBy(o => o.ObservedAt)!, StringComparer.Ordinal);

        List<MetricSnapshot> rows =
        [
            .. entries.Where(e => !PointInTimeEntries.Contains(e.Id.Value)).Select(e => MetricSnapshot.Computed(bucket, e)),
            .. latest.Values.Select(o => MetricSnapshot.Observed(bucket, o)),
            .. entries
                .Where(e => PointInTimeEntries.Contains(e.Id.Value) && !latest.ContainsKey(e.Id.Value))
                .Select(e => MetricSnapshot.Unobserved(bucket, e)),
        ];

        // One SaveChanges is one transaction, so a bucket is stored whole or not at all.
        dbContext.Set<MetricSnapshot>().AddRange(rows);
        await dbContext.SaveChangesAsync(cancellationToken);
        dbContext.ChangeTracker.Clear();
    }

    private async Task PruneObservationsAsync(
        DateTimeOffset now,
        IReadOnlyList<SnapshotBucket> unfilled,
        CancellationToken cancellationToken)
    {
        DateTimeOffset keepFrom = unfilled
            .Select(b => b.Start)
            .Append(SnapshotBucket.Containing(BucketKind.Week, now).Start)
            .Min();

        await dbContext.Set<MetricObservation>()
            .Where(o => o.ObservedAt < keepFrom)
            .ExecuteDeleteAsync(cancellationToken);
    }

    private async Task<IReadOnlyList<MetricEntry>> ComputeAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken)
    {
        Result<IReadOnlyList<MetricEntry>> computed = await builder.RecomputeAsync(from, to, cancellationToken);

        // Every caller passes a window that ends after it starts, the builder's only failure.
        return computed.Match(
            onSuccess: entries => entries,
            onFailure: error => throw new InvalidOperationException(error.Message));
    }
}
