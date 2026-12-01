using System.Text.Json;

using Foundry.Modules.Workers.Domain.ValueObjects;

using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Foundry.Modules.Workers.Infrastructure.Configurations;

/// <summary>Stores a run's friction as <c>[{"category":"missing_tool","note":".."}]</c>, using the verdict schema's tokens.</summary>
internal static class FrictionValueConverters
{
    private const string CategoryProperty = "category";
    private const string NoteProperty = "note";

    // For an optional column: EF stores null without calling the converter, so the lambdas never see null.
    internal static readonly ValueConverter<IReadOnlyList<FrictionItem>?, string> OptionalConverter = new(
        friction => Serialize(friction!),
        json => TryDeserialize(json));

    internal static readonly ValueComparer<IReadOnlyList<FrictionItem>?> OptionalComparer = new(
        (left, right) => left == null ? right == null : right != null && left.SequenceEqual(right),
        friction => friction == null ? 0 : friction.Aggregate(0, (hash, item) => HashCode.Combine(hash, item)),
        friction => friction == null ? null : friction.ToList());

    private static string Serialize(IReadOnlyList<FrictionItem> friction)
    {
        using MemoryStream buffer = new();
        using (Utf8JsonWriter writer = new(buffer))
        {
            writer.WriteStartArray();
            foreach (FrictionItem item in friction)
            {
                writer.WriteStartObject();
                writer.WriteString(CategoryProperty, FrictionCategoryTokens.ToToken(item.Category));
                writer.WriteString(NoteProperty, item.Note);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        return System.Text.Encoding.UTF8.GetString(buffer.ToArray());
    }

    // A stored value that no longer reads as friction (edited by hand) reads as unknown rather than failing the query.
    private static List<FrictionItem>? TryDeserialize(string json)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;

            if (root.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            List<FrictionItem> items = [];

            foreach (JsonElement element in root.EnumerateArray())
            {
                if (ReadItem(element) is not { } item)
                {
                    return null;
                }

                items.Add(item);
            }

            return items;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static FrictionItem? ReadItem(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object
            || !element.TryGetProperty(CategoryProperty, out JsonElement category)
            || category.ValueKind != JsonValueKind.String
            || FrictionCategoryTokens.FromToken(category.GetString()!) is not { } parsed
            || !element.TryGetProperty(NoteProperty, out JsonElement note)
            || note.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        return FrictionItem.TryCreate(parsed, note.GetString()!);
    }
}
