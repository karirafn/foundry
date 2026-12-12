using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Shared;

namespace Foundry.Modules.Improvement.Domain.Snapshots;

/// <summary>
/// One Metric Entry as stored for one finished bucket: its figure and the definition it was computed under, so a
/// reader can tell which definition applies after a definition changes. Kept without expiry; an id retired in code
/// stays readable, as nothing here resolves it against current definitions.
/// </summary>
internal sealed class MetricSnapshot
{
    // Private parameterless constructor for EF Core materialization.
    private MetricSnapshot()
    {
        EntryId = string.Empty;
        Key = string.Empty;
        Definition = string.Empty;
    }

    private MetricSnapshot(
        SnapshotBucket bucket,
        string entryId,
        string key,
        MonitoredRepositoryId? repositoryId,
        decimal? value,
        decimal? denominator,
        int? unknownCount,
        bool noData,
        MetricDirection direction,
        string definition)
    {
        BucketKind = bucket.Kind;
        BucketStart = bucket.Start;
        EntryId = entryId;
        Key = key;
        RepositoryId = repositoryId;
        Value = value;
        Denominator = denominator;
        UnknownCount = unknownCount;
        NoData = noData;
        Direction = direction;
        Definition = definition;
    }

    public BucketKind BucketKind { get; private set; }

    public DateTimeOffset BucketStart { get; private set; }

    public string EntryId { get; private set; }

    public string Key { get; private set; }

    public MonitoredRepositoryId? RepositoryId { get; private set; }

    public decimal? Value { get; private set; }

    public decimal? Denominator { get; private set; }

    public int? UnknownCount { get; private set; }

    public bool NoData { get; private set; }

    public MetricDirection Direction { get; private set; }

    public string Definition { get; private set; }

    /// <summary>The entry as computed over the bucket.</summary>
    public static MetricSnapshot Computed(SnapshotBucket bucket, MetricEntry entry) =>
        new(
            bucket,
            entry.Id.Value,
            entry.Family.Key,
            entry.RepositoryId,
            entry.Value,
            entry.Denominator,
            entry.UnknownCount,
            entry.NoData,
            entry.Direction,
            entry.Definition);

    /// <summary>A point-in-time entry as last observed inside the bucket.</summary>
    public static MetricSnapshot Observed(SnapshotBucket bucket, MetricObservation observation) =>
        new(
            bucket,
            observation.EntryId,
            observation.Key,
            repositoryId: null,
            observation.Value,
            observation.Denominator,
            observation.UnknownCount,
            observation.NoData,
            observation.Direction,
            observation.Definition);

    /// <summary>A point-in-time entry never observed inside the bucket: no data, never its value at fill time.</summary>
    public static MetricSnapshot Unobserved(SnapshotBucket bucket, MetricEntry entry) =>
        new(
            bucket,
            entry.Id.Value,
            entry.Family.Key,
            entry.RepositoryId,
            value: null,
            denominator: null,
            unknownCount: null,
            noData: true,
            entry.Direction,
            entry.Definition);
}
