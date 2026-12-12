using Foundry.Modules.Improvement.Domain.ValueObjects;

namespace Foundry.Modules.Improvement.Domain.Snapshots;

internal enum BucketKind
{
    Day,
    Week,
}

internal static class BucketKindTokens
{
    public static TokenTable<BucketKind> Table { get; } = new(
        ("day", BucketKind.Day),
        ("week", BucketKind.Week));
}

/// <summary>
/// One Metric Snapshot bucket: a UTC day (00:00 to 00:00) or an ISO week (Monday 00:00 UTC to Monday 00:00 UTC),
/// half-open. Buckets are UTC, so daylight-saving changes never stretch or shrink one.
/// </summary>
internal sealed record SnapshotBucket
{
    private SnapshotBucket(BucketKind kind, DateTimeOffset start)
    {
        Kind = kind;
        Start = start;
    }

    public BucketKind Kind { get; }

    public DateTimeOffset Start { get; }

    public DateTimeOffset End => Start + Length(Kind);

    public static TimeSpan Length(BucketKind kind) => kind == BucketKind.Day ? TimeSpan.FromDays(1) : TimeSpan.FromDays(7);

    /// <summary>The bucket of <paramref name="kind"/> that holds <paramref name="instant"/>.</summary>
    public static SnapshotBucket Containing(BucketKind kind, DateTimeOffset instant)
    {
        DateTime day = instant.UtcDateTime.Date;

        if (kind == BucketKind.Week)
        {
            // DayOfWeek counts from Sunday; an ISO week starts on Monday.
            int sinceMonday = ((int)day.DayOfWeek + 6) % 7;
            day = day.AddDays(-sinceMonday);
        }

        return new SnapshotBucket(kind, new DateTimeOffset(day, TimeSpan.Zero));
    }

    /// <summary>
    /// The buckets of <paramref name="kind"/> from the one holding <paramref name="first"/> that ended at or before
    /// <paramref name="now"/>, oldest first.
    /// </summary>
    public static IEnumerable<SnapshotBucket> FinishedSince(BucketKind kind, DateTimeOffset first, DateTimeOffset now)
    {
        for (SnapshotBucket bucket = Containing(kind, first); bucket.End <= now; bucket = bucket.Next())
        {
            yield return bucket;
        }
    }

    public SnapshotBucket Next() => new(Kind, End);
}
