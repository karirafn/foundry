using System.Text.Json;
using System.Text.Json.Nodes;

using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.ValueObjects;

namespace Foundry.Modules.Workers.Features.Verdicts;

/// <summary>
/// The postmortem role's typed verdict, mirroring <c>workers/roles/postmortem/verdict.schema.json</c>: a required
/// <c>diagnosis</c> (<c>category</c>, <c>summary</c> of at most <see cref="SummaryMaxLength"/> characters, at least one
/// <c>evidence</c> id), the shared <c>friction</c>, and an optional single <c>suggestion</c>.
/// </summary>
internal sealed record PostmortemVerdict(
    PostmortemDiagnosis Diagnosis,
    PostmortemSuggestion? Suggestion,
    IReadOnlyList<FrictionItem> Friction)
{
    internal const int SummaryMaxLength = 300;

    private const string DiagnosisProperty = "diagnosis";
    private const string SuggestionProperty = "suggestion";
    private const string CategoryProperty = "category";
    private const string SummaryProperty = "summary";
    private const string EvidenceProperty = "evidence";

    /// <summary>The diagnosis <c>category</c> tokens of the schema.</summary>
    internal static readonly IReadOnlySet<string> Categories = new HashSet<string>(StringComparer.Ordinal)
    {
        "missing_tool",
        "unclear_spec",
        "missing_context",
        "flaky_checks",
        "review_disagreement",
        "model_limit",
        "environment",
        "foundry_defect",
        "other",
    };

    private static readonly HashSet<string> SuggestionProperties = new HashSet<string>(StringComparer.Ordinal)
    {
        "target", "title", SummaryProperty, "change", "acceptanceCriteria", "type", "benefit", "effort", "confidence",
        EvidenceProperty,
    };

    /// <summary>Returns the verdict, or <see langword="null"/> when <paramref name="output"/> breaks the schema.</summary>
    public static PostmortemVerdict? TryParse(JsonObject output)
    {
        ArgumentNullException.ThrowIfNull(output);

        if (output.Any(property => property.Key is not (DiagnosisProperty or SuggestionProperty or VerdictFrictionReader.FrictionProperty))
            || VerdictFrictionReader.TryRead(output[VerdictFrictionReader.FrictionProperty]) is not { } friction
            || output[DiagnosisProperty] is not JsonObject diagnosisNode
            || diagnosisNode.Count != 3
            || VerdictQuestionsReader.ReadString(diagnosisNode[CategoryProperty]) is not { } category
            || !Categories.Contains(category)
            || ReadText(diagnosisNode[SummaryProperty], SummaryMaxLength) is not { } summary
            || ReadIds(diagnosisNode[EvidenceProperty]) is not { } evidence)
        {
            return null;
        }

        PostmortemSuggestion? suggestion = null;

        if (output.ContainsKey(SuggestionProperty))
        {
            if (TryReadSuggestion(output[SuggestionProperty]) is not { } read)
            {
                return null;
            }

            suggestion = read;
        }

        PostmortemDiagnosis diagnosis = new(
            category,
            summary,
            evidence,
            [.. friction.Select(item => new PostmortemFriction(FrictionCategoryTokens.ToToken(item.Category), item.Note))]);

        return new PostmortemVerdict(diagnosis, suggestion, friction);
    }

    private static PostmortemSuggestion? TryReadSuggestion(JsonNode? node)
    {
        if (node is not JsonObject suggestion
            || suggestion.Any(property => !SuggestionProperties.Contains(property.Key))
            || suggestion.Count != SuggestionProperties.Count
            || VerdictQuestionsReader.ReadString(suggestion["target"]) is not ("foundry" or "repository") ||
            ReadText(suggestion["title"], 120) is not { } title
            || ReadText(suggestion[SummaryProperty], 500) is not { } summary
            || ReadText(suggestion["change"], 1500) is not { } change
            || ReadTexts(suggestion["acceptanceCriteria"]) is not { } criteria
            || VerdictQuestionsReader.ReadString(suggestion["type"]) is not { } type
            || ReadBenefit(suggestion["benefit"]) is not { } benefit
            || VerdictQuestionsReader.ReadString(suggestion["effort"]) is not { } effort
            || VerdictQuestionsReader.ReadString(suggestion["confidence"]) is not { } confidence
            || ReadIds(suggestion[EvidenceProperty]) is not { } evidence)
        {
            return null;
        }

        return new PostmortemSuggestion(
            TargetsRepository: VerdictQuestionsReader.ReadString(suggestion["target"]) == "repository",
            title,
            summary,
            change,
            criteria,
            type,
            benefit,
            effort,
            confidence,
            evidence);
    }

    private static string? ReadText(JsonNode? node, int maxLength) =>
        VerdictQuestionsReader.ReadString(node) is { Length: > 0 } text && text.Length <= maxLength && !string.IsNullOrWhiteSpace(text)
            ? text
            : null;

    private static List<string>? ReadTexts(JsonNode? node)
    {
        if (node is not JsonArray { Count: > 0 } array)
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

    private static List<string>? ReadIds(JsonNode? node)
    {
        if (ReadTexts(node) is not { } ids || ids.Any(id => !IsFactId(id)))
        {
            return null;
        }

        return ids;
    }

    private static bool IsFactId(string id) => id.Length > 1 && id[0] == 'i' && id.Skip(1).All(char.IsAsciiDigit);

    private static int? ReadBenefit(JsonNode? node)
    {
        if (node is null || node.GetValueKind() != JsonValueKind.Number)
        {
            return null;
        }

        return node is JsonValue value && value.TryGetValue(out int benefit) && benefit is >= 1 and <= 5 ? benefit : null;
    }
}

internal sealed class PostmortemVerdictParser : IWorkerVerdictParser
{
    public WorkerRole Role => WorkerRole.Postmortem;

    public RunVerdict Parse(JsonObject structuredOutput) =>
        PostmortemVerdict.TryParse(structuredOutput) is { } verdict
            ? RunVerdict.Done(verdict.Friction)
            : RunVerdict.Invalid();
}
