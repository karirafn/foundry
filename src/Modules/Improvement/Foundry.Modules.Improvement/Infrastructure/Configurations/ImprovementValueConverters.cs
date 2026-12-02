using System.Globalization;
using System.Text.Json;

using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Contracts;

using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Foundry.Modules.Improvement.Infrastructure.Configurations;

internal static class ImprovementValueConverters
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    // Stored as ISO 8601 TEXT, the convention the other modules use, so a later window query translates to SQL.
    internal static readonly ValueConverter<DateTimeOffset, string> Timestamp = new(
        value => value.UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
        text => DateTimeOffset.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind));

    internal static readonly ValueConverter<SuggestionText, string> Text = new(
        text => text.Value,
        value => SuggestionText.FromStored(value));

    internal static readonly ValueConverter<Benefit, int> BenefitValue = new(
        benefit => benefit.Value,
        value => Benefit.FromStored(value));

    internal static readonly ValueConverter<IReadOnlyList<SuggestionText>, string> AcceptanceCriteria = new(
        criteria => JsonSerializer.Serialize(criteria.Select(c => c.Value).ToList(), JsonOptions),
        json => DeserializeCriteria(json));

    internal static readonly ValueComparer<IReadOnlyList<SuggestionText>> AcceptanceCriteriaComparer = new(
        (left, right) => left!.SequenceEqual(right!),
        criteria => criteria.Aggregate(0, (hash, item) => HashCode.Combine(hash, item)),
        criteria => criteria.ToList());

    internal static readonly ValueConverter<IReadOnlyList<string>, string> Strings = new(
        values => JsonSerializer.Serialize(values.ToList(), JsonOptions),
        json => JsonSerializer.Deserialize<List<string>>(json, JsonOptions) ?? new List<string>());

    internal static readonly ValueComparer<IReadOnlyList<string>> StringsComparer = new(
        (left, right) => left!.SequenceEqual(right!),
        values => values.Aggregate(0, (hash, item) => HashCode.Combine(hash, item)),
        values => values.ToList());

    internal static readonly ValueConverter<IReadOnlyList<EvidenceSnapshot>, string> Evidence = new(
        evidence => JsonSerializer.Serialize(evidence.Select(ToStored).ToList(), JsonOptions),
        json => DeserializeEvidence(json));

    internal static readonly ValueComparer<IReadOnlyList<EvidenceSnapshot>> EvidenceComparer = new(
        (left, right) => left!.SequenceEqual(right!),
        evidence => evidence.Aggregate(0, (hash, item) => HashCode.Combine(hash, item.EntryId)),
        evidence => evidence.ToList());

    internal static ValueConverter<TValue, string> Tokens<TValue>(TokenTable<TValue> table)
        where TValue : struct, Enum =>
        new(value => table.ToToken(value), token => table.FromToken(token)!.Value);

    private static List<SuggestionText> DeserializeCriteria(string json) =>
        [.. (JsonSerializer.Deserialize<List<string>>(json, JsonOptions) ?? []).Select(SuggestionText.FromStored)];

    private static List<EvidenceSnapshot> DeserializeEvidence(string json) =>
        [.. (JsonSerializer.Deserialize<List<StoredEvidence>>(json, JsonOptions) ?? []).Select(FromStored)];

    private static StoredEvidence ToStored(EvidenceSnapshot snapshot) =>
        new(
            snapshot.EntryId,
            snapshot.Definition,
            snapshot.Value,
            snapshot.Denominator,
            [.. snapshot.RunIds],
            snapshot.RepositoryId?.Value,
            snapshot.RepositoryScoped);

    private static EvidenceSnapshot FromStored(StoredEvidence stored) =>
        new(
            stored.EntryId,
            stored.Definition,
            stored.Value,
            stored.Denominator,
            stored.RunIds,
            stored.RepositoryId is { } repositoryId ? MonitoredRepositoryId.From(repositoryId) : null,
            stored.RepositoryScoped);

    private sealed record StoredEvidence(
        string EntryId,
        string Definition,
        decimal? Value,
        decimal? Denominator,
        List<Guid> RunIds,
        Guid? RepositoryId,
        bool RepositoryScoped);
}
