using System.Text.Json.Nodes;

using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.ValueObjects;

namespace Foundry.Modules.Workers.Features.Verdicts;

/// <summary>What an implement run reports: it finished, or it needs answers from a person first.</summary>
internal enum ImplementOutcome
{
    Done,
    NeedsInput,
}

/// <summary>
/// The pull request text a <c>done</c> implement verdict proposes (ADR 0100). Either part is <see langword="null"/>
/// when its value breaks the value object's rules, so publishing falls back to the issue title or the commit subjects.
/// </summary>
internal sealed record ImplementPullRequest(
    PullRequestSummary? Summary,
    PullRequestDescription? Description,
    IReadOnlyList<ListedScreenshot> Screenshots);

/// <summary>
/// The implement role's typed verdict, mirroring <c>workers/roles/implement/verdict.schema.json</c>:
/// <c>{"outcome": "done" | "needs_input", "questions": [...], "pullRequest": {"summary": ..., "changes": [...], ...}}</c>, with
/// <c>questions</c> required for <c>needs_input</c>, <c>pullRequest</c> required for <c>done</c>, and <c>friction</c> always required.
/// </summary>
internal sealed record ImplementVerdict(
    ImplementOutcome Outcome,
    IReadOnlyList<InputQuestion> Questions,
    ImplementPullRequest? PullRequest,
    IReadOnlyList<FrictionItem> Friction)
{
    internal const string OutcomeProperty = "outcome";
    internal const string QuestionsProperty = "questions";
    internal const string PullRequestProperty = "pullRequest";
    internal const string SummaryProperty = "summary";
    internal const string ChangesProperty = "changes";
    internal const string VerificationProperty = "verification";
    internal const string CauseProperty = "cause";
    internal const string AttentionProperty = "attention";
    internal const string NotesProperty = "notes";
    internal const string ScreenshotsProperty = "screenshots";
    internal const string ScreenshotsSkippedProperty = "screenshotsSkipped";
    internal const string DescriptionItemsProperty = "descriptionItems";
    internal const string DescriptionItemIdProperty = "id";
    internal const string DescriptionItemTextProperty = "text";
    internal const string CriterionTestsProperty = "criterionTests";
    internal const string CriterionIdProperty = "id";
    internal const string CriterionTestListProperty = "tests";
    internal const string CriterionNoTestProperty = "noTest";
    internal const string TestFileProperty = "file";
    internal const string TestNameProperty = "name";
    internal const string ScreenshotFileProperty = "file";
    internal const string ScreenshotCaptionProperty = "caption";
    internal const string DoneToken = "done";
    internal const string NeedsInputToken = "needs_input";

    private static readonly HashSet<string> PullRequestProperties =
        [SummaryProperty, ChangesProperty, VerificationProperty, CauseProperty, AttentionProperty, NotesProperty, ScreenshotsProperty,
        ScreenshotsSkippedProperty, DescriptionItemsProperty, CriterionTestsProperty];

    /// <summary>Returns the verdict, or <see langword="null"/> when <paramref name="output"/> breaks the schema.</summary>
    public static ImplementVerdict? TryParse(JsonObject output)
    {
        ArgumentNullException.ThrowIfNull(output);

        foreach (KeyValuePair<string, JsonNode?> property in output)
        {
            if (property.Key is not (OutcomeProperty or QuestionsProperty or PullRequestProperty or VerdictFrictionReader.FrictionProperty))
            {
                return null;
            }
        }

        ImplementOutcome? outcome = VerdictQuestionsReader.ReadString(output[OutcomeProperty]) switch
        {
            DoneToken => ImplementOutcome.Done,
            NeedsInputToken => ImplementOutcome.NeedsInput,
            _ => null,
        };

        if (outcome is null || VerdictFrictionReader.TryRead(output[VerdictFrictionReader.FrictionProperty]) is not { } friction)
        {
            return null;
        }

        IReadOnlyList<InputQuestion> questions = [];

        if (output.ContainsKey(QuestionsProperty))
        {
            if (VerdictQuestionsReader.TryRead(output[QuestionsProperty]) is not { } read)
            {
                return null;
            }

            questions = read;
        }

        bool hasPullRequest = output.TryGetPropertyValue(PullRequestProperty, out JsonNode? pullRequestNode);
        ImplementPullRequest? pullRequest = hasPullRequest ? TryReadPullRequest(pullRequestNode) : null;

        if (hasPullRequest && pullRequest is null)
        {
            return null;
        }

        return outcome switch
        {
            ImplementOutcome.NeedsInput when questions.Count == 0 => null,
            ImplementOutcome.Done when pullRequest is null => null,
            _ => new ImplementVerdict(outcome.Value, questions, pullRequest, friction),
        };
    }

    // The object's shape is the schema's (the property types, nothing else); a value breaking a value object's rules
    // only loses that part, so a done verdict is never rejected over its pull request text.
    private static ImplementPullRequest? TryReadPullRequest(JsonNode? node)
    {
        if (node is not JsonObject pullRequest
            || pullRequest.Any(property => !PullRequestProperties.Contains(property.Key))
            || VerdictQuestionsReader.ReadString(pullRequest[SummaryProperty]) is not { } summary
            || ReadStrings(pullRequest[ChangesProperty]) is not { } changes
            || ReadStrings(pullRequest[VerificationProperty]) is not { } verification
            || !TryReadOptional(pullRequest, CauseProperty, VerdictQuestionsReader.ReadString, out string? cause)
            || !TryReadOptional(pullRequest, AttentionProperty, ReadStrings, out IReadOnlyList<string>? attention)
            || !TryReadOptional(pullRequest, NotesProperty, VerdictQuestionsReader.ReadString, out string? notes)
            || !TryReadOptional(pullRequest, ScreenshotsProperty, ReadScreenshots, out IReadOnlyList<ListedScreenshot>? screenshots)
            || !TryReadOptional(pullRequest, ScreenshotsSkippedProperty, VerdictQuestionsReader.ReadString, out string? screenshotsSkipped)
            || !TryReadOptional(pullRequest, DescriptionItemsProperty, ReadDescriptionItems, out IReadOnlyList<RunDescriptionItemAnswer>? descriptionItems)
            || !TryReadOptional(pullRequest, CriterionTestsProperty, ReadCriterionTests, out IReadOnlyList<RunCriterionTests>? criterionTests))
        {
            return null;
        }

        RunPullRequestDescription draft = new(cause, changes, verification, attention ?? [], notes, screenshotsSkipped)
        {
            DescriptionItems = descriptionItems ?? [],
            CriterionTests = criterionTests ?? [],
        };
        return new ImplementPullRequest(
            PullRequestSummary.TryCreate(summary),
            PullRequestDescription.TryCreate(draft),
            screenshots ?? []);
    }

    /// <summary>Returns the array's strings, or <see langword="null"/> when <paramref name="node"/> is not an array of strings.</summary>
    internal static IReadOnlyList<string>? ReadStrings(JsonNode? node)
    {
        if (node is not JsonArray array)
        {
            return null;
        }

        List<string> strings = [];

        foreach (JsonNode? item in array)
        {
            if (VerdictQuestionsReader.ReadString(item) is not { } value)
            {
                return null;
            }

            strings.Add(value);
        }

        return strings;
    }

    /// <summary>
    /// Returns the listed screenshots, or <see langword="null"/> when <paramref name="node"/> breaks the schema's shape: not
    /// an array of at most <see cref="ListedScreenshot.MaxCount"/> objects holding exactly a string <c>file</c> and
    /// <c>caption</c>. An entry whose values break the name or caption rules is dropped, as is a repeated name, so it
    /// never reaches the Publisher.
    /// </summary>
    internal static IReadOnlyList<ListedScreenshot>? ReadScreenshots(JsonNode? node)
    {
        if (node is not JsonArray array || array.Count > ListedScreenshot.MaxCount)
        {
            return null;
        }

        List<(string? File, string? Caption)> entries = [];

        foreach (JsonNode? item in array)
        {
            if (item is not JsonObject entry
                || entry.Any(property => property.Key is not (ScreenshotFileProperty or ScreenshotCaptionProperty))
                || VerdictQuestionsReader.ReadString(entry[ScreenshotFileProperty]) is not { } file
                || VerdictQuestionsReader.ReadString(entry[ScreenshotCaptionProperty]) is not { } caption)
            {
                return null;
            }

            entries.Add((file, caption));
        }

        return ListedScreenshot.Valid(entries);
    }

    /// <summary>
    /// Returns the answers as written, or <see langword="null"/> when <paramref name="node"/> is not an array of objects
    /// holding exactly a string <c>id</c> and <c>text</c>. <see cref="PullRequestDescription"/> applies the id and length rules.
    /// </summary>
    internal static IReadOnlyList<RunDescriptionItemAnswer>? ReadDescriptionItems(JsonNode? node)
    {
        if (node is not JsonArray array)
        {
            return null;
        }

        List<RunDescriptionItemAnswer> answers = [];

        foreach (JsonNode? item in array)
        {
            if (item is not JsonObject entry
                || entry.Any(property => property.Key is not (DescriptionItemIdProperty or DescriptionItemTextProperty))
                || VerdictQuestionsReader.ReadString(entry[DescriptionItemIdProperty]) is not { } id
                || VerdictQuestionsReader.ReadString(entry[DescriptionItemTextProperty]) is not { } text)
            {
                return null;
            }

            answers.Add(new RunDescriptionItemAnswer(id, text));
        }

        return answers;
    }

    /// <summary>
    /// Returns the entries as written, or <see langword="null"/> when <paramref name="node"/> is not an array of objects
    /// holding a string <c>id</c>, and optionally a <c>tests</c> array of objects holding exactly a string <c>file</c> and
    /// <c>name</c> and a string <c>noTest</c>, and nothing else. <see cref="PullRequestDescription"/> applies the id, count
    /// and length rules.
    /// </summary>
    internal static IReadOnlyList<RunCriterionTests>? ReadCriterionTests(JsonNode? node)
    {
        if (node is not JsonArray array)
        {
            return null;
        }

        List<RunCriterionTests> entries = [];

        foreach (JsonNode? item in array)
        {
            if (item is not JsonObject entry
                || entry.Any(property => property.Key is not (CriterionIdProperty or CriterionTestListProperty or CriterionNoTestProperty))
                || VerdictQuestionsReader.ReadString(entry[CriterionIdProperty]) is not { } id
                || !TryReadOptional(entry, CriterionTestListProperty, ReadTests, out IReadOnlyList<RunCriterionTest>? tests)
                || !TryReadOptional(entry, CriterionNoTestProperty, VerdictQuestionsReader.ReadString, out string? noTest))
            {
                return null;
            }

            entries.Add(new RunCriterionTests(id, tests ?? [], noTest));
        }

        return entries;
    }

    private static IReadOnlyList<RunCriterionTest>? ReadTests(JsonNode? node)
    {
        if (node is not JsonArray array)
        {
            return null;
        }

        List<RunCriterionTest> tests = [];

        foreach (JsonNode? item in array)
        {
            if (item is not JsonObject test
                || test.Any(property => property.Key is not (TestFileProperty or TestNameProperty))
                || VerdictQuestionsReader.ReadString(test[TestFileProperty]) is not { } file
                || VerdictQuestionsReader.ReadString(test[TestNameProperty]) is not { } name)
            {
                return null;
            }

            tests.Add(new RunCriterionTest(file, name));
        }

        return tests;
    }

    private static bool TryReadOptional<T>(JsonObject owner, string property, Func<JsonNode?, T?> read, out T? value)
        where T : class
    {
        value = null;

        if (!owner.TryGetPropertyValue(property, out JsonNode? node))
        {
            return true;
        }

        value = read(node);
        return value is not null;
    }
}

internal sealed class ImplementVerdictParser : IWorkerVerdictParser
{
    public WorkerRole Role => WorkerRole.Implement;

    public RunVerdict Parse(JsonObject structuredOutput) =>
        ImplementVerdict.TryParse(structuredOutput) switch
        {
            null => RunVerdict.Invalid(),
            { Outcome: ImplementOutcome.NeedsInput } verdict => RunVerdict.NeedsInput(verdict.Questions, verdict.Friction),
            { } verdict => RunVerdict.Done(verdict.Friction),
        };
}
