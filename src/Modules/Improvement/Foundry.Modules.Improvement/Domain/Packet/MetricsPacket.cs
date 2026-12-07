using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Shared;

namespace Foundry.Modules.Improvement.Domain.Packet;

/// <summary>
/// The code-computed metric entries one audit's role may cite, over the audit's window. Kept per audit and pruned
/// after <see cref="RetentionPeriod"/>; a sighting keeps its own snapshot of the entries it cites.
/// </summary>
internal sealed class MetricsPacket : AggregateRoot<MetricsPacketId>
{
    /// <summary>The most bytes the packet's UTF-8 JSON may take, so a role can read all of it.</summary>
    public const int MaxBytes = 160 * 1024;

    /// <summary>
    /// The most run ids and issue ids a packet entry keeps, the newest; a source gives more, which a postmortem fact
    /// and the dashboard still use.
    /// </summary>
    public const int MaxIdsPerEntry = 5;

    public static readonly TimeSpan RetentionPeriod = TimeSpan.FromDays(180);

    // Private parameterless constructor for EF Core materialization.
    private MetricsPacket() : base(default)
    {
    }

    private MetricsPacket(
        MetricsPacketId id,
        Guid auditId,
        DateTimeOffset windowFrom,
        DateTimeOffset windowTo,
        IReadOnlyList<MetricEntry> entries,
        IReadOnlyList<TruncatedList> truncatedLists,
        DateTimeOffset createdAt) : base(id)
    {
        AuditId = auditId;
        WindowFrom = windowFrom;
        WindowTo = windowTo;
        Entries = entries;
        TruncatedLists = truncatedLists;
        CreatedAt = createdAt;
    }

    /// <summary>The audit the packet was built for; a plain id, as the audit record lives elsewhere.</summary>
    public Guid AuditId { get; private set; }

    public DateTimeOffset WindowFrom { get; private set; }

    public DateTimeOffset WindowTo { get; private set; }

    public IReadOnlyList<MetricEntry> Entries { get; private set; } = [];

    public IReadOnlyList<TruncatedList> TruncatedLists { get; private set; } = [];

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>
    /// Assembles the packet and, while its JSON exceeds <see cref="MaxBytes"/>, cuts the longest droppable entry list
    /// (<see cref="ImprovementMetricIds.IsDroppable"/>) by its lowest row: unknown values first, then the lowest value.
    /// </summary>
    public static MetricsPacket Assemble(
        Guid auditId,
        DateTimeOffset windowFrom,
        DateTimeOffset windowTo,
        IReadOnlyList<MetricEntry> entries,
        DateTimeOffset createdAt)
    {
        List<MetricEntry> kept = [.. entries];
        Dictionary<string, int> dropped = new(StringComparer.Ordinal);

        while (SizeOf(auditId, windowFrom, windowTo, kept, ToTruncatedLists(dropped)) > MaxBytes)
        {
            IGrouping<string, MetricEntry>? longest = kept
                .Where(ImprovementMetricIds.IsDroppable)
                .GroupBy(e => ImprovementMetricIds.ListPrefix(e.Id), StringComparer.Ordinal)
                .OrderByDescending(g => g.Count())
                .ThenBy(g => g.Key, StringComparer.Ordinal)
                .FirstOrDefault();

            if (longest is null)
            {
                break;
            }

            MetricEntry lowest = longest
                .OrderBy(e => e.Value is null ? 0 : 1)
                .ThenBy(e => e.Value)
                .ThenByDescending(e => e.Id.Value, StringComparer.Ordinal)
                .First();

            kept.Remove(lowest);
            dropped[longest.Key] = dropped.GetValueOrDefault(longest.Key) + 1;
        }

        return new MetricsPacket(
            MetricsPacketId.New(),
            auditId,
            windowFrom,
            windowTo,
            kept,
            ToTruncatedLists(dropped),
            createdAt);
    }

    public byte[] ToJson() => PacketJson.SerializePacket(AuditId, WindowFrom, WindowTo, Entries, TruncatedLists);

    private static int SizeOf(
        Guid auditId,
        DateTimeOffset windowFrom,
        DateTimeOffset windowTo,
        IReadOnlyList<MetricEntry> entries,
        IReadOnlyList<TruncatedList> truncatedLists) =>
        PacketJson.SerializePacket(auditId, windowFrom, windowTo, entries, truncatedLists).Length;

    private static List<TruncatedList> ToTruncatedLists(Dictionary<string, int> dropped) =>
        [.. dropped.OrderBy(d => d.Key, StringComparer.Ordinal).Select(d => new TruncatedList(d.Key, d.Value))];
}
