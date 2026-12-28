using System.Text.Json;

namespace Foundry.Modules.Workers.Features.Vetting;

/// <summary>
/// Reads the <c>suggestion.json</c> document the Improvement module supplies to a vetting run: an object whose
/// <c>evidence</c> array holds one <c>{entry_id, definition}</c> object per cited entry.
/// </summary>
internal static class VettingSuggestionDocument
{
    /// <summary>The cited entry ids, in document order; <see langword="null"/> when the document has no such shape.</summary>
    public static IReadOnlyList<string>? EvidenceIds(string suggestionJson)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(suggestionJson);

            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("evidence", out JsonElement evidence)
                || evidence.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            List<string> ids = [];
            foreach (JsonElement entry in evidence.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object
                    || !entry.TryGetProperty("entry_id", out JsonElement id)
                    || id.GetString() is not { Length: > 0 } value)
                {
                    return null;
                }

                ids.Add(value);
            }

            return ids;
        }
        catch (JsonException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            // GetString on an entry_id that is not a string.
            return null;
        }
    }
}
