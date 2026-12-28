using System.Text.Json.Nodes;

using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.ValueObjects;

namespace Foundry.Modules.Workers.Features.Verdicts;

/// <summary>What kind of change a triaged issue asks for.</summary>
internal enum TriageIssueKind
{
    Feature,
    Bug,
    Refactor,
    Documentation,
}

/// <summary>
/// The triage role's typed verdict, mirroring <c>workers/roles/triage/verdict.schema.json</c>:
/// <c>{"outcome": "ready" | "needs_input" | "blocked", "kind": "feature" | "bug" | "refactor" | "documentation", "questions": [...], "blockedBy": [{"issue": 15, "reason": "..."}]}</c>,
/// with <c>kind</c> always required, <c>questions</c> required for <c>needs_input</c>, <c>blockedBy</c> required
/// for <c>blocked</c>, <c>demand</c>, <c>demandReason</c>, <c>screenshots</c> and <c>screenshotsReason</c> required for <c>ready</c> and refused for the other outcomes, <c>descriptionItems</c> optional for <c>ready</c> and refused for the other outcomes, and <c>decisions</c> (ADR 0123) optional for <c>ready</c> and <c>needs_input</c> and refused for
/// <c>blocked</c>, and <c>friction</c> required under every outcome. A malformed <c>questions</c>, <c>blockedBy</c> or <c>decisions</c> breaks the verdict under any outcome.
/// </summary>
internal abstract record TriageVerdict(TriageIssueKind Kind)
{
    internal const string OutcomeProperty = "outcome";
    internal const string KindProperty = "kind";
    internal const string QuestionsProperty = "questions";
    internal const string BlockedByProperty = "blockedBy";
    internal const string DecisionsProperty = "decisions";
    internal const string DemandProperty = "demand";
    internal const string DemandReasonProperty = "demandReason";
    internal const string ScreenshotsProperty = "screenshots";
    internal const string ScreenshotsReasonProperty = "screenshotsReason";
    internal const string DescriptionItemsProperty = "descriptionItems";
    internal const string BlockedToken = "blocked";
    internal const string ReadyToken = "ready";
    internal const string NeedsInputToken = "needs_input";

    /// <summary>The <c>kind</c> tokens of the schema and the kind each stands for.</summary>
    internal static readonly IReadOnlyDictionary<string, TriageIssueKind> KindTokens =
        new Dictionary<string, TriageIssueKind>(StringComparer.Ordinal)
        {
            ["feature"] = TriageIssueKind.Feature,
            ["bug"] = TriageIssueKind.Bug,
            ["refactor"] = TriageIssueKind.Refactor,
            ["documentation"] = TriageIssueKind.Documentation,
        };

    /// <summary>The <c>demand</c> tokens of the schema and the demand each stands for.</summary>
    internal static readonly IReadOnlyDictionary<string, ImplementDemand> DemandTokens =
        new Dictionary<string, ImplementDemand>(StringComparer.Ordinal)
        {
            ["routine"] = ImplementDemand.Routine,
            ["demanding"] = ImplementDemand.Demanding,
        };

    /// <summary>The <c>screenshots</c> tokens of the schema and the requirement each stands for.</summary>
    internal static readonly IReadOnlyDictionary<string, ScreenshotRequirement> ScreenshotsTokens =
        new Dictionary<string, ScreenshotRequirement>(StringComparer.Ordinal)
        {
            ["none"] = ScreenshotRequirement.None,
            ["required"] = ScreenshotRequirement.Required,
        };

    /// <summary>
    /// The friction the verdict reported, empty when it reported none. Not part of a verdict's equality: it records how
    /// the run went, not what it decided.
    /// </summary>
    public IReadOnlyList<FrictionItem> Friction { get; init; } = [];

    /// <summary>
    /// The issue can be implemented as written, with the details triage settled itself and its judgment of the
    /// implement work, of the screenshots it owes and of what its pull request description must record.
    /// </summary>
    internal sealed record Ready(
        TriageIssueKind Kind,
        IReadOnlyList<TriageDecision> Decisions,
        ImplementDemand Demand,
        string DemandReason,
        ScreenshotRequirement Screenshots,
        string ScreenshotsReason,
        IReadOnlyList<string>? DescriptionItems = null) : TriageVerdict(Kind)
    {
        public IReadOnlyList<string> DescriptionItems { get; init; } = DescriptionItems ?? [];

        public string DemandReason { get; init; } = DemandReason ?? throw new ArgumentNullException(nameof(DemandReason));

        public string ScreenshotsReason { get; init; } =
            ScreenshotsReason ?? throw new ArgumentNullException(nameof(ScreenshotsReason));

        public bool Equals(Ready? other) =>
            other is not null
            && Kind == other.Kind
            && Decisions.SequenceEqual(other.Decisions)
            && Demand == other.Demand
            && DemandReason == other.DemandReason
            && Screenshots == other.Screenshots
            && ScreenshotsReason == other.ScreenshotsReason
            && DescriptionItems.SequenceEqual(other.DescriptionItems);

        public override int GetHashCode() =>
            HashCode.Combine(Kind, Decisions.Count, Demand, DemandReason, Screenshots, ScreenshotsReason, DescriptionItems.Count);
    }

    /// <summary>The issue cannot be implemented without answers from a person.</summary>
    internal sealed record NeedsInput(
        TriageIssueKind Kind,
        IReadOnlyList<InputQuestion> Questions,
        IReadOnlyList<TriageDecision> Decisions) : TriageVerdict(Kind)
    {
        public bool Equals(NeedsInput? other) =>
            other is not null
            && Kind == other.Kind
            && Questions.SequenceEqual(other.Questions)
            && Decisions.SequenceEqual(other.Decisions);

        public override int GetHashCode() => HashCode.Combine(Kind, Questions.Count, Decisions.Count);
    }

    /// <summary>The issue cannot start until the open issues it depends on close.</summary>
    internal sealed record Blocked(TriageIssueKind Kind, IReadOnlyList<TriageBlocker> BlockedBy) : TriageVerdict(Kind)
    {
        /// <summary>
        /// Why this verdict cannot stand for a run that was supplied <paramref name="suppliedOpenIssueNumbers"/>, or
        /// <see langword="null"/> when it can: a blocker must be one of the supplied open issues. A run with no recorded
        /// set (<see langword="null"/>, dispatched before the set was recorded) rejects every blocked verdict.
        /// </summary>
        public FailureReason.VerdictInvalid? RejectionAgainst(IReadOnlyCollection<int>? suppliedOpenIssueNumbers)
        {
            if (BlockedBy.Count > TriageResult.Blocked.MaxBlockers)
            {
                return FailureReason.VerdictInvalid.BlockersExceedCap(TriageResult.Blocked.MaxBlockers);
            }

            if (suppliedOpenIssueNumbers is null)
            {
                return new FailureReason.VerdictInvalid(FailureReason.VerdictInvalid.NoSuppliedSetDetail);
            }

            HashSet<int> named = [];

            foreach (TriageBlocker blocker in BlockedBy)
            {
                if (blocker.Reason.Length > TriageBlocker.ReasonMaxLength)
                {
                    return FailureReason.VerdictInvalid.BlockerReasonTooLong(blocker.IssueNumber, TriageBlocker.ReasonMaxLength);
                }

                if (!named.Add(blocker.IssueNumber))
                {
                    return FailureReason.VerdictInvalid.BlockerDuplicated(blocker.IssueNumber);
                }

                if (!suppliedOpenIssueNumbers.Contains(blocker.IssueNumber))
                {
                    return FailureReason.VerdictInvalid.BlockerNotSupplied(blocker.IssueNumber);
                }
            }

            return null;
        }

        public bool Equals(Blocked? other) =>
            other is not null && Kind == other.Kind && BlockedBy.SequenceEqual(other.BlockedBy);

        public override int GetHashCode()
        {
            HashCode hash = new();
            hash.Add(Kind);

            foreach (TriageBlocker blocker in BlockedBy)
            {
                hash.Add(blocker);
            }

            return hash.ToHashCode();
        }
    }

    /// <summary>
    /// Returns the verdict, or <see langword="null"/> when <paramref name="output"/> breaks the schema. A well-formed
    /// <c>blockedBy</c> beside a <c>ready</c> or <c>needs_input</c> outcome is ignored, as <c>questions</c> is
    /// beside the other outcomes; a malformed one breaks the verdict under any outcome.
    /// </summary>
    public static TriageVerdict? TryParse(JsonObject output)
    {
        ArgumentNullException.ThrowIfNull(output);

        foreach (KeyValuePair<string, JsonNode?> property in output)
        {
            if (property.Key is not (OutcomeProperty or KindProperty or QuestionsProperty or BlockedByProperty or DecisionsProperty
                or DemandProperty or DemandReasonProperty or ScreenshotsProperty or ScreenshotsReasonProperty or DescriptionItemsProperty
                or VerdictFrictionReader.FrictionProperty))
            {
                return null;
            }
        }

        if (VerdictQuestionsReader.ReadString(output[KindProperty]) is not { } kindToken
            || !KindTokens.TryGetValue(kindToken, out TriageIssueKind kind)
            || VerdictFrictionReader.TryRead(output[VerdictFrictionReader.FrictionProperty]) is not { } friction)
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

        IReadOnlyList<TriageBlocker> blockers = [];

        if (output.ContainsKey(BlockedByProperty))
        {
            if (VerdictBlockersReader.TryRead(output[BlockedByProperty]) is not { } readBlockers)
            {
                return null;
            }

            blockers = readBlockers;
        }

        IReadOnlyList<TriageDecision> decisions = [];
        bool carriesDecisions = output.ContainsKey(DecisionsProperty);

        if (carriesDecisions)
        {
            if (VerdictDecisionsReader.TryRead(output[DecisionsProperty]) is not { } readDecisions)
            {
                return null;
            }

            decisions = readDecisions;
        }

        bool carriesReadyOnly = output.ContainsKey(DemandProperty)
            || output.ContainsKey(DemandReasonProperty)
            || output.ContainsKey(ScreenshotsProperty)
            || output.ContainsKey(ScreenshotsReasonProperty)
            || output.ContainsKey(DescriptionItemsProperty);

        TriageVerdict? verdict = VerdictQuestionsReader.ReadString(output[OutcomeProperty]) switch
        {
            ReadyToken => ReadReady(output, kind, decisions),
            NeedsInputToken when questions.Count > 0 && !carriesReadyOnly => new NeedsInput(kind, questions, decisions),
            BlockedToken when blockers.Count > 0 && !carriesDecisions && !carriesReadyOnly => new Blocked(kind, blockers),
            _ => null,
        };

        return verdict is null ? null : verdict with { Friction = friction };
    }

    private static Ready? ReadReady(JsonObject output, TriageIssueKind kind, IReadOnlyList<TriageDecision> decisions)
    {
        if (VerdictQuestionsReader.ReadString(output[DemandProperty]) is not { } demandToken
            || !DemandTokens.TryGetValue(demandToken, out ImplementDemand demand)
            || VerdictQuestionsReader.ReadString(output[DemandReasonProperty]) is not { } reason
            || !IsOneLineReason(reason, TriageResult.Ready.DemandReasonMaxLength)
            || VerdictQuestionsReader.ReadString(output[ScreenshotsProperty]) is not { } screenshotsToken
            || !ScreenshotsTokens.TryGetValue(screenshotsToken, out ScreenshotRequirement screenshots)
            || VerdictQuestionsReader.ReadString(output[ScreenshotsReasonProperty]) is not { } screenshotsReason
            || !IsOneLineReason(screenshotsReason, TriageResult.Ready.ScreenshotsReasonMaxLength)
            || ReadDescriptionItems(output) is not { } descriptionItems)
        {
            return null;
        }

        return new Ready(kind, decisions, demand, reason, screenshots, screenshotsReason, descriptionItems);
    }

    // An absent list is none; a list that is not an array of one-line strings within the caps breaks the verdict.
    private static List<string>? ReadDescriptionItems(JsonObject output)
    {
        if (!output.TryGetPropertyValue(DescriptionItemsProperty, out JsonNode? node))
        {
            return [];
        }

        if (node is not JsonArray array || array.Count > TriageResult.Ready.MaxDescriptionItems)
        {
            return null;
        }

        List<string> items = new(array.Count);

        foreach (JsonNode? element in array)
        {
            if (VerdictQuestionsReader.ReadString(element) is not { } item
                || !IsOneLineReason(item, TriageResult.Ready.DescriptionItemMaxLength))
            {
                return null;
            }

            items.Add(item);
        }

        return items;
    }

    // Length counts UTF-16 code units, the unit TriageResult.Ready checks its reason caps in on both sides.
    private static bool IsOneLineReason(string reason, int maxLength) =>
        !string.IsNullOrWhiteSpace(reason)
        && reason.Length <= maxLength
        && reason.IndexOfAny(['\r', '\n']) < 0;
}

/// <summary>
/// Records a triage verdict: <c>ready</c> and <c>blocked</c> as <see cref="RunVerdictStatus.Done"/>, <c>needs_input</c> with its questions.
/// The run's outcome comes from the typed <see cref="TriageVerdict"/> itself (ADR 0097).
/// </summary>
internal sealed class TriageVerdictParser : IWorkerVerdictParser
{
    public WorkerRole Role => WorkerRole.Triage;

    public RunVerdict Parse(JsonObject structuredOutput) =>
        TriageVerdict.TryParse(structuredOutput) switch
        {
            TriageVerdict.NeedsInput needsInput => RunVerdict.NeedsInput(needsInput.Questions, needsInput.Friction),
            { } verdict => RunVerdict.Done(verdict.Friction),
            _ => RunVerdict.Invalid(),
        };
}
