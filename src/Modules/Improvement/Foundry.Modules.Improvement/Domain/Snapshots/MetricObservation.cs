using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Shared;

namespace Foundry.Modules.Improvement.Domain.Snapshots;

/// <summary>
/// A point-in-time entry (<see cref="PointInTimeEntries"/>) as one hourly tick saw it, kept until the buckets it falls
/// in are filled.
/// </summary>
internal sealed class MetricObservation
{
    // Private parameterless constructor for EF Core materialization.
    private MetricObservation()
    {
        EntryId = string.Empty;
        Key = string.Empty;
        Definition = string.Empty;
    }

    private MetricObservation(MetricEntry entry, DateTimeOffset observedAt)
    {
        EntryId = entry.Id.Value;
        ObservedAt = observedAt;
        Key = entry.Family.Key;
        Value = entry.Value;
        Denominator = entry.Denominator;
        UnknownCount = entry.UnknownCount;
        NoData = entry.NoData;
        Direction = entry.Direction;
        Definition = entry.Definition;
    }

    public string EntryId { get; private set; }

    public DateTimeOffset ObservedAt { get; private set; }

    public string Key { get; private set; }

    public decimal? Value { get; private set; }

    public decimal? Denominator { get; private set; }

    public int? UnknownCount { get; private set; }

    public bool NoData { get; private set; }

    public MetricDirection Direction { get; private set; }

    public string Definition { get; private set; }

    public static MetricObservation Of(MetricEntry entry, DateTimeOffset observedAt) => new(entry, observedAt);
}
