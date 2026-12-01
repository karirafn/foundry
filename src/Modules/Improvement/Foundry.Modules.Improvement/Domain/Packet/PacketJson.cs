using System.Text.Json;

using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Shared;

namespace Foundry.Modules.Improvement.Domain.Packet;

/// <summary>The packet's JSON form: what the size cap measures, what a role reads and what is stored.</summary>
internal static class PacketJson
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    public static byte[] SerializePacket(
        Guid auditId,
        DateTimeOffset windowFrom,
        DateTimeOffset windowTo,
        IReadOnlyList<MetricEntry> entries,
        IReadOnlyList<TruncatedList> truncatedLists) =>
        JsonSerializer.SerializeToUtf8Bytes(
            new PacketDocument(
                auditId,
                windowFrom,
                windowTo,
                [.. entries.Select(ToStored)],
                [.. truncatedLists.Select(ToStored)]),
            Options);

    public static string SerializeEntries(IReadOnlyList<MetricEntry> entries) =>
        JsonSerializer.Serialize(entries.Select(ToStored).ToList(), Options);

    public static IReadOnlyList<MetricEntry> DeserializeEntries(string json) =>
        [.. (JsonSerializer.Deserialize<List<StoredEntry>>(json, Options) ?? []).Select(FromStored)];

    public static string SerializeTruncatedLists(IReadOnlyList<TruncatedList> lists) =>
        JsonSerializer.Serialize(lists.Select(ToStored).ToList(), Options);

    public static IReadOnlyList<TruncatedList> DeserializeTruncatedLists(string json) =>
        [.. (JsonSerializer.Deserialize<List<StoredTruncation>>(json, Options) ?? [])
            .Select(t => new TruncatedList(t.Prefix, t.DroppedCount))];

    private static StoredEntry ToStored(MetricEntry entry) =>
        new(
            entry.Id.Value,
            entry.Definition,
            entry.Value,
            entry.Denominator,
            entry.NoData,
            entry.UnknownCount,
            entry.IsNew,
            [.. entry.RunIds],
            [.. entry.IssueIds],
            entry.RepositoryId?.Value,
            [.. entry.Items]);

    private static StoredTruncation ToStored(TruncatedList list) => new(list.Prefix, Truncated: true, list.DroppedCount);

    private static MetricEntry FromStored(StoredEntry stored)
    {
        MetricEntryId id = MetricEntryId.Create(stored.Id).Match(
            onSuccess: v => v,
            onFailure: e => throw new InvalidOperationException($"A stored metric entry is invalid: {e.Message}"));

        return MetricEntry.Create(
                id,
                stored.Definition,
                stored.Value,
                stored.Denominator,
                stored.RunIds,
                stored.RepositoryId is { } repositoryId ? MonitoredRepositoryId.From(repositoryId) : null,
                stored.IssueIds,
                stored.UnknownCount,
                stored.NoData,
                stored.Items,
                stored.IsNew)
            .Match(
                onSuccess: v => v,
                onFailure: e => throw new InvalidOperationException($"A stored metric entry is invalid: {e.Message}"));
    }

    private sealed record PacketDocument(
        Guid AuditId,
        DateTimeOffset WindowFrom,
        DateTimeOffset WindowTo,
        List<StoredEntry> Entries,
        List<StoredTruncation> TruncatedLists);

    private sealed record StoredEntry(
        string Id,
        string Definition,
        decimal? Value,
        decimal? Denominator,
        bool NoData,
        int? UnknownCount,
        bool IsNew,
        List<Guid> RunIds,
        List<Guid> IssueIds,
        Guid? RepositoryId,
        List<string> Items);

    private sealed record StoredTruncation(string Prefix, bool Truncated, int DroppedCount);
}
