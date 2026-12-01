using System.Text.Json.Nodes;

using Foundry.Modules.Workers.Domain.ValueObjects;

namespace Foundry.Modules.Workers.Features.Verdicts;

/// <summary>
/// Reads the shared <c>friction</c> definition (<c>workers/roles/shared/verdict.defs.json</c>): an array of at most
/// <see cref="FrictionItem.MaxItems"/> <c>{"category", "note"}</c> objects with no other properties. Every role verdict
/// requires it and reads it here.
/// </summary>
internal static class VerdictFrictionReader
{
    internal const string FrictionProperty = "friction";
    internal const string CategoryProperty = "category";
    internal const string NoteProperty = "note";

    private const int PropertyCount = 2;

    /// <summary>Returns the items, or <see langword="null"/> when <paramref name="node"/> breaks the definition.</summary>
    public static IReadOnlyList<FrictionItem>? TryRead(JsonNode? node)
    {
        if (node is not JsonArray array || array.Count > FrictionItem.MaxItems)
        {
            return null;
        }

        List<FrictionItem> items = new(array.Count);

        foreach (JsonNode? entry in array)
        {
            if (TryReadItem(entry) is not { } item)
            {
                return null;
            }

            items.Add(item);
        }

        return items;
    }

    private static FrictionItem? TryReadItem(JsonNode? node)
    {
        if (node is not JsonObject entry
            || entry.Count != PropertyCount
            || VerdictQuestionsReader.ReadString(entry[CategoryProperty]) is not { } token
            || FrictionCategoryTokens.FromToken(token) is not { } category
            || VerdictQuestionsReader.ReadString(entry[NoteProperty]) is not { } note)
        {
            return null;
        }

        return FrictionItem.TryCreate(category, note);
    }
}
