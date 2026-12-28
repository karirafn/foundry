using System.Text.Json.Nodes;

using Foundry.Modules.Improvement.Contracts.Events;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.ValueObjects;

namespace Foundry.Modules.Workers.Features.Verdicts;

/// <summary>
/// The vetting role's typed verdict, mirroring <c>workers/roles/vetting/verdict.schema.json</c>: a <c>verdict</c> of
/// <see cref="SuggestionVettingVerdicts.Holds"/>, <see cref="SuggestionVettingVerdicts.Rework"/> or
/// <see cref="SuggestionVettingVerdicts.Dismiss"/>, a <c>reason</c> of at most <see cref="ReasonMaxLength"/> characters,
/// the <c>files</c> that decided it, the shared <c>friction</c>, and <c>reworked</c> for a rework only. Whether a rework's
/// evidence ids were supplied to the run is checked by the outcome resolver, which holds the run.
/// </summary>
internal sealed record VettingVerdict(
    string Verdict,
    string Reason,
    IReadOnlyList<string> Files,
    IReadOnlyList<FrictionItem> Friction,
    SuggestionVettingRework? Reworked)
{
    internal const int ReasonMaxLength = 300;

    private const string VerdictProperty = "verdict";
    private const string ReasonProperty = "reason";
    private const string FilesProperty = "files";
    private const string ReworkedProperty = "reworked";
    private const int MaxFiles = 20;
    private const int MaxEvidence = 20;
    private const int MaxCriteria = 10;

    private static readonly HashSet<string> RequiredProperties = new(StringComparer.Ordinal)
    {
        VerdictProperty, ReasonProperty, FilesProperty, VerdictFrictionReader.FrictionProperty,
    };

    private static readonly HashSet<string> ReworkedProperties = new(StringComparer.Ordinal)
    {
        "title", "summary", "change", "acceptanceCriteria", "target", "evidence",
    };

    /// <summary>Returns the verdict, or <see langword="null"/> when <paramref name="output"/> breaks the schema.</summary>
    public static VettingVerdict? TryParse(JsonObject output)
    {
        ArgumentNullException.ThrowIfNull(output);

        if (output.Any(property => !RequiredProperties.Contains(property.Key) && property.Key != ReworkedProperty)
            || RequiredProperties.Any(property => !output.ContainsKey(property))
            || VerdictQuestionsReader.ReadString(output[VerdictProperty]) is not { } verdict
            || verdict is not (SuggestionVettingVerdicts.Holds or SuggestionVettingVerdicts.Rework or SuggestionVettingVerdicts.Dismiss)
            || ReadText(output[ReasonProperty], ReasonMaxLength) is not { } reason
            || ReadTexts(output[FilesProperty], 0, MaxFiles, 300) is not { } files
            || VerdictFrictionReader.TryRead(output[VerdictFrictionReader.FrictionProperty]) is not { } friction)
        {
            return null;
        }

        bool isRework = verdict == SuggestionVettingVerdicts.Rework;

        if (isRework != output.ContainsKey(ReworkedProperty))
        {
            return null;
        }

        SuggestionVettingRework? reworked = null;
        if (isRework && (reworked = ReadRework(output[ReworkedProperty])) is null)
        {
            return null;
        }

        return new VettingVerdict(verdict, reason, files, friction, reworked);
    }

    private static SuggestionVettingRework? ReadRework(JsonNode? node)
    {
        if (node is not JsonObject rework
            || rework.Count != ReworkedProperties.Count
            || rework.Any(property => !ReworkedProperties.Contains(property.Key))
            || ReadText(rework["title"], 120) is not { } title
            || ReadText(rework["summary"], 500) is not { } summary
            || ReadText(rework["change"], 1500) is not { } change
            || ReadTexts(rework["acceptanceCriteria"], 1, MaxCriteria, 300) is not { } criteria
            || VerdictQuestionsReader.ReadString(rework["target"]) is not { } target
            || target is not (SuggestionVettingTargets.Foundry or SuggestionVettingTargets.Repository)
            || ReadTexts(rework["evidence"], 0, MaxEvidence, 100) is not { } evidence)
        {
            return null;
        }

        return new SuggestionVettingRework(title, summary, change, criteria, target, evidence);
    }

    private static string? ReadText(JsonNode? node, int maxLength) =>
        VerdictQuestionsReader.ReadString(node) is { Length: > 0 } text && text.Length <= maxLength && !string.IsNullOrWhiteSpace(text)
            ? text
            : null;

    private static List<string>? ReadTexts(JsonNode? node, int minItems, int maxItems, int maxLength)
    {
        if (node is not JsonArray array || array.Count < minItems || array.Count > maxItems)
        {
            return null;
        }

        List<string> texts = [];
        foreach (JsonNode? item in array)
        {
            if (ReadText(item, maxLength) is not { } text)
            {
                return null;
            }

            texts.Add(text);
        }

        return texts;
    }
}

internal sealed class VettingVerdictParser : IWorkerVerdictParser
{
    public WorkerRole Role => WorkerRole.Vetting;

    public RunVerdict Parse(JsonObject structuredOutput) =>
        VettingVerdict.TryParse(structuredOutput) is { } verdict
            ? RunVerdict.Done(verdict.Friction)
            : RunVerdict.Invalid();
}
