using System.Text.Json;

using Foundry.Modules.Workers.Domain.ValueObjects;

using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Foundry.Modules.Workers.Infrastructure.Configurations;

/// <summary>
/// Stores <see cref="ToolErrorCounts"/> as
/// <c>{"failedToolCalls":{..},"missingBinaries":{..},"structuredOutputViolations":{..}}</c>.
/// </summary>
internal static class ToolErrorCountsValueConverters
{
    private const string FailedToolCallsProperty = "failedToolCalls";
    private const string MissingBinariesProperty = "missingBinaries";
    private const string StructuredOutputViolationsProperty = "structuredOutputViolations";

    // For an optional column: EF stores null without calling the converter, so the lambdas never see null.
    internal static readonly ValueConverter<ToolErrorCounts?, string> OptionalConverter = new(
        counts => Serialize(counts!),
        json => TryDeserialize(json));

    internal static readonly ValueComparer<ToolErrorCounts?> OptionalComparer = new(
        (left, right) => Equals(left, right),
        counts => counts == null ? 0 : counts.GetHashCode(),
        counts => counts);

    private static string Serialize(ToolErrorCounts counts)
    {
        using MemoryStream buffer = new();
        using (Utf8JsonWriter writer = new(buffer))
        {
            writer.WriteStartObject();
            WriteCounts(writer, FailedToolCallsProperty, counts.FailedToolCalls);
            WriteCounts(writer, MissingBinariesProperty, counts.MissingBinaries);
            WriteCounts(writer, StructuredOutputViolationsProperty, counts.StructuredOutputViolations);
            writer.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static void WriteCounts(Utf8JsonWriter writer, string propertyName, IReadOnlyDictionary<string, int> counts)
    {
        writer.WriteStartObject(propertyName);
        foreach ((string name, int count) in counts.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            writer.WriteNumber(name, count);
        }

        writer.WriteEndObject();
    }

    // A stored value that no longer reads as counts (edited by hand) reads as unknown rather than failing the query.
    private static ToolErrorCounts? TryDeserialize(string json)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;

            if (root.ValueKind != JsonValueKind.Object
                || ReadCounts(root, FailedToolCallsProperty) is not { } failedToolCalls
                || ReadCounts(root, MissingBinariesProperty) is not { } missingBinaries
                || ReadOptionalCounts(root, StructuredOutputViolationsProperty) is not { } structuredOutputViolations)
            {
                return null;
            }

            return ToolErrorCounts.Create(failedToolCalls, missingBinaries, structuredOutputViolations);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            return null;
        }
    }

    // Rows counted before violations were recorded lack the property; their transcripts were still captured, so they read
    // as no violations rather than unknown.
    private static Dictionary<string, int>? ReadOptionalCounts(JsonElement root, string propertyName) =>
        root.TryGetProperty(propertyName, out _)
            ? ReadCounts(root, propertyName)
            : new Dictionary<string, int>(StringComparer.Ordinal);

    private static Dictionary<string, int>? ReadCounts(JsonElement root, string propertyName)
    {
        if (!root.TryGetProperty(propertyName, out JsonElement element) || element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        Dictionary<string, int> counts = new(StringComparer.Ordinal);

        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (property.Value.ValueKind != JsonValueKind.Number || !property.Value.TryGetInt32(out int count))
            {
                return null;
            }

            counts[property.Name] = count;
        }

        return counts;
    }
}
