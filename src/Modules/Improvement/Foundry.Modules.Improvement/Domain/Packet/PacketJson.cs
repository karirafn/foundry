using System.Text.Json;
using System.Text.Json.Serialization;

using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Shared;

namespace Foundry.Modules.Improvement.Domain.Packet;

/// <summary>
/// The packet's JSON forms. The role reads, and the size cap measures, a document that states each family's definition
/// template once in <c>definitions</c> and names each entry's family and key. A stored entry keeps its resolved
/// definition beside its family, key and template, so it never depends on a template that changes later.
/// </summary>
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
                DefinitionsOf(entries),
                [.. entries.Select(ToRoleEntry)],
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

    /// <summary>Each family's template, keyed by family in ordinal order; a family's entries share one template.</summary>
    private static SortedDictionary<string, string> DefinitionsOf(IReadOnlyList<MetricEntry> entries)
    {
        SortedDictionary<string, string> definitions = new(StringComparer.Ordinal);
        foreach (MetricEntry entry in entries)
        {
            definitions.TryAdd(entry.Family.Name, entry.Family.Template);
        }

        return definitions;
    }

    private static RoleEntry ToRoleEntry(MetricEntry entry) =>
        new(
            entry.Id.Value,
            entry.Family.Name,
            entry.Family.Key,
            entry.Value,
            entry.Denominator,
            entry.NoData,
            entry.UnknownCount,
            entry.IsNew,
            entry.RunIds.Count == 0 ? null : [.. entry.RunIds],
            entry.IssueIds.Count == 0 ? null : [.. entry.IssueIds],
            entry.RepositoryId?.Value,
            entry.Items.Count == 0 ? null : [.. entry.Items],
            ToJson(entry.Trend));

    private static StoredEntry ToStored(MetricEntry entry) =>
        new(
            entry.Id.Value,
            entry.Definition,
            entry.Family.Name,
            entry.Family.Key,
            entry.Family.Template,
            entry.Value,
            entry.Denominator,
            entry.NoData,
            entry.UnknownCount,
            entry.IsNew,
            [.. entry.RunIds],
            [.. entry.IssueIds],
            entry.RepositoryId?.Value,
            [.. entry.Items],
            ToJson(entry.Trend));

    private static TrendJson? ToJson(MetricTrend? trend) =>
        trend is null ? null : new TrendJson(trend.Median, trend.Value, TrendMarkTokens.Table.ToToken(trend.Mark));

    private static MetricTrend? FromJson(TrendJson? trend) =>
        trend is null
            ? null
            : new MetricTrend(
                trend.Median,
                trend.Value,
                TrendMarkTokens.Table.FromToken(trend.Mark)
                    ?? throw new InvalidOperationException($"A stored metric entry has an unknown trend mark '{trend.Mark}'."));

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
                stored.IsNew,
                family: stored.Family is { } family
                    ? new EntryFamily(family, stored.Key ?? string.Empty, stored.Template ?? stored.Definition)
                    : null,
                trend: FromJson(stored.Trend))
            .Match(
                onSuccess: v => v,
                onFailure: e => throw new InvalidOperationException($"A stored metric entry is invalid: {e.Message}"));
    }

    private sealed record PacketDocument(
        Guid AuditId,
        DateTimeOffset WindowFrom,
        DateTimeOffset WindowTo,
        SortedDictionary<string, string> Definitions,
        List<RoleEntry> Entries,
        List<StoredTruncation> TruncatedLists);

    /// <summary>
    /// An entry as the role reads it. A false mark, a missing count or repository and an empty list are left out, so
    /// every entry fits under the size cap; the value and denominator are always written, as unknown is never 0.
    /// </summary>
    private sealed record RoleEntry(
        string Id,
        string Family,
        string Key,
        decimal? Value,
        decimal? Denominator,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool NoData,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? UnknownCount,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool IsNew,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] List<Guid>? RunIds,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] List<Guid>? IssueIds,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? RepositoryId,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] List<string>? Items,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TrendJson? Trend);

    /// <summary>
    /// A stored entry; one built before families existed has no family, key or template, and one built before trends
    /// existed, or with no trend, has no trend.
    /// </summary>
    private sealed record StoredEntry(
        string Id,
        string Definition,
        string? Family,
        string? Key,
        string? Template,
        decimal? Value,
        decimal? Denominator,
        bool NoData,
        int? UnknownCount,
        bool IsNew,
        List<Guid> RunIds,
        List<Guid> IssueIds,
        Guid? RepositoryId,
        List<string> Items,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TrendJson? Trend);

    private sealed record TrendJson(decimal Median, decimal Value, string Mark);

    private sealed record StoredTruncation(string Prefix, bool Truncated, int DroppedCount);
}
