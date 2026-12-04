using System.Text.Json;
using System.Text.Json.Nodes;

using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.ValueObjects;

namespace Foundry.Modules.Workers.Features.Verdicts;

/// <summary>
/// The retrospective role's typed verdict, mirroring <c>workers/roles/retrospective/verdict.schema.json</c>: a
/// <c>summary</c> of at most <see cref="SummaryMaxLength"/> characters, the shared <c>friction</c>, and the arrays
/// <c>suggestions</c>, <c>sightings</c>, <c>withdrawals</c> and <c>reverts</c>. Ids and targets are only read here; the
/// Improvement intake checks them against what the run was supplied.
/// </summary>
internal sealed record RetrospectiveVerdict(
    string Summary,
    IReadOnlyList<FrictionItem> Friction,
    IReadOnlyList<RetrospectiveSuggestion> Suggestions,
    IReadOnlyList<RetrospectiveSighting> Sightings,
    IReadOnlyList<RetrospectiveWithdrawal> Withdrawals,
    IReadOnlyList<RetrospectiveSuggestion> Reverts)
{
    internal const int SummaryMaxLength = 500;

    private const int MaxProposals = 5;
    private const string SummaryProperty = "summary";
    private const string EvidenceProperty = "evidence";
    private const string FilesProperty = "files";
    private const string RevertOfProperty = "revertOf";
    private const string NoteProperty = "note";
    private const string ImplementedKind = "implemented";
    private const int ImplementedNoteMaxLength = 200;

    private static readonly HashSet<string> TopLevelProperties = new(StringComparer.Ordinal)
    {
        SummaryProperty, VerdictFrictionReader.FrictionProperty, "suggestions", "sightings", "withdrawals", "reverts",
    };

    private static readonly HashSet<string> RequiredSuggestionProperties = new(StringComparer.Ordinal)
    {
        "target", "title", SummaryProperty, "change", "acceptanceCriteria", "type", "benefit", "effort", "confidence",
        EvidenceProperty,
    };

    /// <summary>Returns the verdict, or <see langword="null"/> when <paramref name="output"/> breaks the schema.</summary>
    public static RetrospectiveVerdict? TryParse(JsonObject output)
    {
        ArgumentNullException.ThrowIfNull(output);

        if (output.Count != TopLevelProperties.Count
            || output.Any(property => !TopLevelProperties.Contains(property.Key))
            || VerdictFrictionReader.TryRead(output[VerdictFrictionReader.FrictionProperty]) is not { } friction
            || ReadText(output[SummaryProperty], SummaryMaxLength) is not { } summary
            || ReadArray(output["suggestions"], MaxProposals, node => ReadSuggestion(node, isRevert: false)) is not { } suggestions
            || ReadArray(output["sightings"], int.MaxValue, ReadSighting) is not { } sightings
            || ReadArray(output["withdrawals"], int.MaxValue, ReadWithdrawal) is not { } withdrawals
            || ReadArray(output["reverts"], MaxProposals, node => ReadSuggestion(node, isRevert: true)) is not { } reverts)
        {
            return null;
        }

        return new RetrospectiveVerdict(summary, friction, suggestions, sightings, withdrawals, reverts);
    }

    private static List<T>? ReadArray<T>(JsonNode? node, int maxItems, Func<JsonNode?, T?> read)
        where T : class
    {
        if (node is not JsonArray array || array.Count > maxItems)
        {
            return null;
        }

        List<T> items = [];
        foreach (JsonNode? item in array)
        {
            if (read(item) is not { } value)
            {
                return null;
            }

            items.Add(value);
        }

        return items;
    }

    private static RetrospectiveSuggestion? ReadSuggestion(JsonNode? node, bool isRevert)
    {
        if (node is not JsonObject suggestion
            || suggestion.Any(property => !RequiredSuggestionProperties.Contains(property.Key)
                && property.Key != FilesProperty
                && !(isRevert && property.Key == RevertOfProperty))
            || RequiredSuggestionProperties.Any(property => !suggestion.ContainsKey(property))
            || ReadText(suggestion["target"], 100) is not { } target
            || ReadText(suggestion["title"], 120) is not { } title
            || ReadText(suggestion[SummaryProperty], 500) is not { } summary
            || ReadText(suggestion["change"], 1500) is not { } change
            || ReadTexts(suggestion["acceptanceCriteria"], 1, 10) is not { } criteria
            || VerdictQuestionsReader.ReadString(suggestion["type"]) is not { } type
            || ReadBenefit(suggestion["benefit"]) is not { } benefit
            || VerdictQuestionsReader.ReadString(suggestion["effort"]) is not { } effort
            || VerdictQuestionsReader.ReadString(suggestion["confidence"]) is not { } confidence
            || ReadTexts(suggestion[EvidenceProperty], 1, 20) is not { } evidence)
        {
            return null;
        }

        List<string> files = [];
        if (suggestion.ContainsKey(FilesProperty))
        {
            if (ReadTexts(suggestion[FilesProperty], 0, 20) is not { } read)
            {
                return null;
            }

            files = read;
        }

        string? revertOf = isRevert ? ReadText(suggestion[RevertOfProperty], 100) : null;
        if (isRevert && revertOf is null)
        {
            return null;
        }

        return new RetrospectiveSuggestion(
            target, title, summary, change, criteria, type, benefit, effort, confidence, evidence, files, revertOf);
    }

    private static RetrospectiveSighting? ReadSighting(JsonNode? node)
    {
        if (node is not JsonObject sighting
            || sighting.Any(property => property.Key is not ("suggestionId" or EvidenceProperty or "reRaiseReason"))
            || ReadText(sighting["suggestionId"], 100) is not { } suggestionId
            || ReadTexts(sighting[EvidenceProperty], 1, 20) is not { } evidence)
        {
            return null;
        }

        string? reason = null;
        if (sighting.ContainsKey("reRaiseReason") && (reason = ReadText(sighting["reRaiseReason"], 300)) is null)
        {
            return null;
        }

        return new RetrospectiveSighting(suggestionId, evidence, reason);
    }

    private static RetrospectiveWithdrawal? ReadWithdrawal(JsonNode? node)
    {
        if (node is not JsonObject withdrawal
            || withdrawal.Any(property => property.Key is not ("suggestionId" or "kind" or EvidenceProperty or "supersededBy" or FilesProperty or NoteProperty))
            || ReadText(withdrawal["suggestionId"], 100) is not { } suggestionId
            || VerdictQuestionsReader.ReadString(withdrawal["kind"]) is not { } kind)
        {
            return null;
        }

        if (kind == ImplementedKind)
        {
            return withdrawal.ContainsKey(EvidenceProperty)
                || withdrawal.ContainsKey("supersededBy")
                || ReadTexts(withdrawal[FilesProperty], 1, 20) is not { } files
                || ReadText(withdrawal[NoteProperty], ImplementedNoteMaxLength) is not { } note
                    ? null
                    : new RetrospectiveWithdrawal(suggestionId, kind, [], null, files, note);
        }

        if (kind is not ("resolved" or "superseded")
            || withdrawal.ContainsKey(FilesProperty)
            || withdrawal.ContainsKey(NoteProperty))
        {
            return null;
        }

        List<string> evidence = [];
        if (withdrawal.ContainsKey(EvidenceProperty))
        {
            if (ReadTexts(withdrawal[EvidenceProperty], 1, 20) is not { } read)
            {
                return null;
            }

            evidence = read;
        }

        string? supersededBy = null;
        if (withdrawal.ContainsKey("supersededBy") && (supersededBy = ReadText(withdrawal["supersededBy"], 100)) is null)
        {
            return null;
        }

        return new RetrospectiveWithdrawal(suggestionId, kind, evidence, supersededBy, [], null);
    }

    private static string? ReadText(JsonNode? node, int maxLength) =>
        VerdictQuestionsReader.ReadString(node) is { Length: > 0 } text && text.Length <= maxLength && !string.IsNullOrWhiteSpace(text)
            ? text
            : null;

    private static List<string>? ReadTexts(JsonNode? node, int minItems, int maxItems)
    {
        if (node is not JsonArray array || array.Count < minItems || array.Count > maxItems)
        {
            return null;
        }

        List<string> texts = [];
        foreach (JsonNode? item in array)
        {
            if (ReadText(item, 300) is not { } text)
            {
                return null;
            }

            texts.Add(text);
        }

        return texts;
    }

    private static int? ReadBenefit(JsonNode? node)
    {
        if (node is null || node.GetValueKind() != JsonValueKind.Number)
        {
            return null;
        }

        return node is JsonValue value && value.TryGetValue(out int benefit) && benefit is >= 1 and <= 5 ? benefit : null;
    }
}

internal sealed class RetrospectiveVerdictParser : IWorkerVerdictParser
{
    public WorkerRole Role => WorkerRole.Retrospective;

    public RunVerdict Parse(JsonObject structuredOutput) =>
        RetrospectiveVerdict.TryParse(structuredOutput) is { } verdict
            ? RunVerdict.Done(verdict.Friction)
            : RunVerdict.Invalid();
}
