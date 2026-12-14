using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.ValueObjects;

namespace Foundry.Modules.Workers.Features.Verdicts;

/// <summary>
/// A reviewer's answer for one dimension. Whether the dimension has findings is not the reviewer's to answer: code
/// derives the recorded <see cref="ReviewDimensionStatus"/> from the findings and criteria.
/// </summary>
internal enum ReviewDimensionAnswer
{
    Checked,
    NotApplicable,
}

/// <summary>
/// The review role's typed verdict, mirroring <c>workers/roles/review/verdict.schema.json</c> (ADR 0113): a summary,
/// findings, an answer for each of the seven dimensions, an answer per acceptance criterion, a tests assessment, and an
/// answer per introduced dependency finding.
/// It carries no outcome: code derives one in <see cref="CheckAgainst"/>.
/// </summary>
internal sealed partial record ReviewVerdict(
    string Summary,
    IReadOnlyList<ReviewFinding> Findings,
    IReadOnlyList<ReviewDimension> Dimensions,
    IReadOnlyList<ReviewCriterionAnswer> Criteria,
    ReviewTests Tests,
    IReadOnlyList<ReviewScanFindingAnswer> ScanFindings)
{
    internal const string SummaryProperty = "summary";
    internal const string FindingsProperty = "findings";
    internal const string DimensionsProperty = "dimensions";
    internal const string CriteriaProperty = "criteria";
    internal const string TestsProperty = "tests";
    internal const string ScanFindingsProperty = "scanFindings";

    internal const string PathProperty = "path";
    internal const string LineProperty = "line";
    internal const string SeverityProperty = "severity";
    internal const string CategoryProperty = "category";
    internal const string RuleProperty = "rule";
    internal const string BodyProperty = "body";

    internal const string PrincipleProperty = "principle";
    internal const string FileProperty = "file";
    internal const string QuoteProperty = "quote";

    internal const string StatusProperty = "status";
    internal const string NoteProperty = "note";

    internal const string IdProperty = "id";
    internal const string EvidenceProperty = "evidence";
    internal const string DispositionProperty = "disposition";

    internal const string AssessmentProperty = "assessment";
    internal const string ReasonProperty = "reason";
    internal const string CoveringTestsProperty = "coveringTests";

    internal const string PipelineEvidenceProperty = "pipelineEvidence";
    internal const string JobProperty = "job";

    internal const string CriterionIdPattern = "^AC[0-9]+$";
    internal const string ScanFindingIdPattern = "^SF[0-9]+$";

    /// <summary>The evidence a <c>covered_by_checks</c> answer is recorded with when the checks gate did not pass.</summary>
    internal const string CoveredByChecksUnavailableEvidence =
        "covered_by_checks was unavailable because checks did not pass on the reviewed commit.";

    /// <summary>The evidence a supplied criterion the reviewer did not answer is recorded with.</summary>
    internal const string NotAnsweredEvidence = "Not answered by the reviewer; recorded not_verifiable by code.";

    /// <summary>The evidence a <c>met</c> answer is recorded with when its quoted job log line is not in the supplied excerpt.</summary>
    internal const string PipelineQuoteNotFoundEvidence =
        "The quoted job log line is not in that job's supplied log excerpt; recorded not_verifiable by code.";

    internal static readonly string[] TopLevelProperties =
        [
            SummaryProperty,
            FindingsProperty,
            DimensionsProperty,
            CriteriaProperty,
            TestsProperty,
            ScanFindingsProperty,
            VerdictFrictionReader.FrictionProperty,
        ];

    internal static readonly string[] FindingProperties =
        [PathProperty, LineProperty, SeverityProperty, CategoryProperty, RuleProperty, BodyProperty];

    internal static readonly string[] RuleProperties = [PrincipleProperty, FileProperty, QuoteProperty];

    internal static readonly string[] DimensionProperties = [StatusProperty, NoteProperty];

    internal static readonly string[] CriterionProperties = [IdProperty, StatusProperty, EvidenceProperty, PipelineEvidenceProperty];

    internal static readonly string[] CriterionRequiredProperties = [IdProperty, StatusProperty, EvidenceProperty];

    internal static readonly string[] PipelineEvidenceProperties = [JobProperty, QuoteProperty];

    internal static readonly string[] ScanFindingProperties = [IdProperty, DispositionProperty, EvidenceProperty];

    internal static readonly string[] TestsProperties = [AssessmentProperty, ReasonProperty, CoveringTestsProperty];

    /// <summary>The schema's <c>severity</c> tokens.</summary>
    internal static readonly IReadOnlyDictionary<string, ReviewSeverity> SeverityTokens =
        new Dictionary<string, ReviewSeverity>(StringComparer.Ordinal)
        {
            ["blocking"] = ReviewSeverity.Blocking,
            ["advisory"] = ReviewSeverity.Advisory,
        };

    /// <summary>The schema's <c>category</c> tokens, which are also the <c>dimensions</c> keys, in the schema's order.</summary>
    internal static readonly IReadOnlyList<KeyValuePair<string, ReviewCategory>> CategoryTokens =
    [
        new("correctness", ReviewCategory.Correctness),
        new("criteria", ReviewCategory.Criteria),
        new("tests", ReviewCategory.Tests),
        new("security", ReviewCategory.Security),
        new("quality", ReviewCategory.Quality),
        new("design", ReviewCategory.Design),
        new("conventions", ReviewCategory.Conventions),
    ];

    /// <summary>The schema's dimension <c>status</c> tokens.</summary>
    internal static readonly IReadOnlyDictionary<string, ReviewDimensionAnswer> DimensionAnswerTokens =
        new Dictionary<string, ReviewDimensionAnswer>(StringComparer.Ordinal)
        {
            ["checked"] = ReviewDimensionAnswer.Checked,
            ["not_applicable"] = ReviewDimensionAnswer.NotApplicable,
        };

    /// <summary>The schema's criterion <c>status</c> tokens.</summary>
    internal static readonly IReadOnlyDictionary<string, ReviewCriterionStatus> CriterionStatusTokens =
        new Dictionary<string, ReviewCriterionStatus>(StringComparer.Ordinal)
        {
            ["met"] = ReviewCriterionStatus.Met,
            ["unmet"] = ReviewCriterionStatus.Unmet,
            ["not_verifiable"] = ReviewCriterionStatus.NotVerifiable,
            ["covered_by_checks"] = ReviewCriterionStatus.CoveredByChecks,
        };

    /// <summary>The schema's scan finding <c>disposition</c> tokens.</summary>
    internal static readonly IReadOnlyDictionary<string, ScanFindingDisposition> DispositionTokens =
        new Dictionary<string, ScanFindingDisposition>(StringComparer.Ordinal)
        {
            ["blocking"] = ScanFindingDisposition.Blocking,
            ["advisory"] = ScanFindingDisposition.Advisory,
            ["not_exploitable"] = ScanFindingDisposition.NotExploitable,
        };

    /// <summary>The schema's tests <c>assessment</c> tokens.</summary>
    internal static readonly IReadOnlyDictionary<string, ReviewTestsAssessment> AssessmentTokens =
        new Dictionary<string, ReviewTestsAssessment>(StringComparer.Ordinal)
        {
            ["adequate"] = ReviewTestsAssessment.Adequate,
            ["missing"] = ReviewTestsAssessment.Missing,
            ["not_needed"] = ReviewTestsAssessment.NotNeeded,
        };

    // A blocking finding in these categories is a matter of taste unless it cites a rule (ADR 0113).
    private static readonly HashSet<ReviewCategory> RuleBackedCategories =
        [ReviewCategory.Quality, ReviewCategory.Design, ReviewCategory.Conventions];

    /// <summary>
    /// The friction the verdict reported, empty when it reported none. Not part of the verdict's equality: it records
    /// how the run went, not what it judged.
    /// </summary>
    public IReadOnlyList<FrictionItem> Friction { get; init; } = [];

    /// <summary>
    /// Returns the verdict, or <see langword="null"/> when <paramref name="output"/> breaks the schema's shape: an
    /// unknown or missing property, a wrong type, or a token outside its enum.
    /// </summary>
    public static ReviewVerdict? TryParse(JsonObject output)
    {
        ArgumentNullException.ThrowIfNull(output);

        if (!HasExactly(output, TopLevelProperties, TopLevelProperties)
            || VerdictQuestionsReader.ReadString(output[SummaryProperty]) is not { Length: > 0 } summary
            || ReadFindings(output[FindingsProperty]) is not { } findings
            || ReadCriteria(output[CriteriaProperty]) is not { } criteria
            || ReadDimensions(output[DimensionsProperty], findings, criteria) is not { } dimensions
            || ReadTests(output[TestsProperty]) is not { } tests
            || ReadScanFindings(output[ScanFindingsProperty]) is not { } scanFindings
            || VerdictFrictionReader.TryRead(output[VerdictFrictionReader.FrictionProperty]) is not { } friction)
        {
            return null;
        }

        return new ReviewVerdict(summary, findings, dimensions, criteria, tests, scanFindings) { Friction = friction };
    }


    /// <summary>
    /// Checks the verdict against the facts the run was supplied and the principle ids its role could cite, applies the
    /// fixed fallback of every consistency rule it breaks, recording each as an adjustment, and derives its outcome.
    /// </summary>
    public Valid CheckAgainst(SuppliedReviewFacts facts, IReadOnlySet<string> principleIds) =>
        Valid.Check(this, facts, principleIds);

    public bool Equals(ReviewVerdict? other) =>
        other is not null
        && Summary == other.Summary
        && Findings.SequenceEqual(other.Findings)
        && Dimensions.SequenceEqual(other.Dimensions)
        && Criteria.SequenceEqual(other.Criteria)
        && Tests.Assessment == other.Tests.Assessment
        && Tests.Reason == other.Tests.Reason
        && Tests.CoveringTests.SequenceEqual(other.Tests.CoveringTests)
        && ScanFindings.SequenceEqual(other.ScanFindings);

    public override int GetHashCode() => HashCode.Combine(Summary, Findings.Count, Criteria.Count, Tests.Assessment);

    /// <summary>
    /// A verdict checked against its run's facts, with every fallback code applied to it, the adjustments that record
    /// them, and the outcome code derived from it.
    /// </summary>
    internal sealed record Valid
    {
        private Valid(
            ReviewVerdict verdict,
            SuppliedReviewFacts facts,
            IReadOnlyList<ReviewVerdictAdjustment> adjustments,
            ReviewVerdictOutcome outcome)
        {
            Verdict = verdict;
            Facts = facts;
            Adjustments = adjustments;
            Outcome = outcome;
        }

        public ReviewVerdict Verdict { get; }

        public SuppliedReviewFacts Facts { get; }

        /// <summary>The fallbacks code applied to the verdict, in check order.</summary>
        public IReadOnlyList<ReviewVerdictAdjustment> Adjustments { get; }

        public ReviewVerdictOutcome Outcome { get; }

        /// <summary>The verdict's blocking findings, in its order.</summary>
        public IReadOnlyList<ReviewFinding> BlockingFindings =>
            [.. Verdict.Findings.Where(finding => finding.Severity == ReviewSeverity.Blocking)];

        /// <summary>The ids of the criteria judged unmet, in the verdict's order.</summary>
        public IReadOnlyList<string> UnmetCriteria =>
            [.. Verdict.Criteria.Where(answer => answer.Status == ReviewCriterionStatus.Unmet).Select(answer => answer.Id)];

        /// <summary>The verdict's advisory findings, in its order.</summary>
        public IReadOnlyList<ReviewFinding> AdvisoryFindings =>
            [.. Verdict.Findings.Where(finding => finding.Severity == ReviewSeverity.Advisory)];

        /// <summary>
        /// The criteria judged unmet, in the verdict's order, each with its supplied text and the reviewer's evidence.
        /// The check leaves exactly the supplied ids answered, so every unmet id has its text.
        /// </summary>
        public IReadOnlyList<ReviewUnmetCriterion> UnmetCriterionDetails =>
            [.. Verdict.Criteria
                .Where(answer => answer.Status == ReviewCriterionStatus.Unmet)
                .Select(answer => new ReviewUnmetCriterion(
                    answer.Id,
                    Facts.Criteria.Single(criterion => criterion.Id == answer.Id).Text,
                    answer.Evidence))];

        /// <summary>
        /// The verdict as its run records it: with its outcome, its adjustments, and the commit and patch-id it judged.
        /// </summary>
        public RecordedReviewVerdict ToRecorded() =>
            new(
                Verdict.Summary,
                Verdict.Findings,
                Verdict.Dimensions,
                Verdict.Criteria,
                Verdict.Tests,
                Outcome,
                Facts.ReviewedCommit.Value,
                Facts.PatchId?.Value,
                Adjustments: Adjustments,
                ScanFindings: Verdict.ScanFindings);

        // Every rule has a fixed fallback rather than a rejection (ADR 0113): a rejected verdict fails open and loses
        // its findings, and by the time it is checked the reviewer's session is gone. Each step reads the verdict as
        // adjusted so far, and its adjustments are appended in this order.
        internal static Valid Check(
            ReviewVerdict verdict,
            SuppliedReviewFacts facts,
            IReadOnlySet<string> principleIds)
        {
            ArgumentNullException.ThrowIfNull(facts);
            ArgumentNullException.ThrowIfNull(principleIds);

            List<ReviewVerdictAdjustment> adjustments = [];

            ReviewVerdict adjusted = WithRulesAdjusted(verdict, principleIds, adjustments);
            adjusted = WithCriteriaAdjusted(adjusted, facts, adjustments);
            adjusted = WithScanFindingsAdjusted(adjusted, facts, adjustments);
            adjusted = WithTestsAdjusted(adjusted, facts, adjustments);
            adjusted = WithUnsupportedDelegationsDowngraded(adjusted, facts, adjustments);
            adjusted = WithUnfoundPipelineQuotesDowngraded(adjusted, facts, adjustments);

            return new Valid(adjusted, facts, adjustments, DeriveOutcome(adjusted, facts, wasAdjusted: adjustments.Count > 0));
        }

        // A delegation to checks that did not pass is recorded not_verifiable (ADR 0119): the downgrade only makes the
        // outcome less permissive.
        private static ReviewVerdict WithUnsupportedDelegationsDowngraded(
            ReviewVerdict verdict,
            SuppliedReviewFacts facts,
            List<ReviewVerdictAdjustment> adjustments)
        {
            string[] delegated =
                [.. verdict.Criteria.Where(answer => answer.Status == ReviewCriterionStatus.CoveredByChecks).Select(answer => answer.Id)];

            if (facts.ChecksPassed || delegated.Length == 0)
            {
                return verdict;
            }

            adjustments.Add(Adjustment(
                $"Review verdict answers criteria {string.Join(", ", delegated)} covered_by_checks, but checks did not pass on the reviewed commit; they are recorded not_verifiable"));

            return verdict with
            {
                Criteria = [.. verdict.Criteria.Select(answer => answer.Status == ReviewCriterionStatus.CoveredByChecks
                    ? answer with { Status = ReviewCriterionStatus.NotVerifiable, Evidence = CoveredByChecksUnavailableEvidence }
                    : answer)],
            };
        }

        // A met answer resting on a job log line the supplied excerpt does not hold is recorded not_verifiable (ADR 0143):
        // code, not the reviewer's reading, confirms the log says what the answer claims.
        private static ReviewVerdict WithUnfoundPipelineQuotesDowngraded(
            ReviewVerdict verdict,
            SuppliedReviewFacts facts,
            List<ReviewVerdictAdjustment> adjustments)
        {
            string[] unfound =
                [.. verdict.Criteria.Where(answer => IsUnfoundPipelineQuote(answer, facts.Pipeline)).Select(answer => answer.Id)];

            if (unfound.Length == 0)
            {
                return verdict;
            }

            adjustments.Add(Adjustment(
                $"Review verdict answers criteria {string.Join(", ", unfound)} met from a quoted job log line that is not in the supplied excerpt of that job; they are recorded not_verifiable"));

            return verdict with
            {
                Criteria = [.. verdict.Criteria.Select(answer => IsUnfoundPipelineQuote(answer, facts.Pipeline)
                    ? answer with { Status = ReviewCriterionStatus.NotVerifiable, Evidence = PipelineQuoteNotFoundEvidence }
                    : answer)],
            };
        }

        private static bool IsUnfoundPipelineQuote(ReviewCriterionAnswer answer, PipelineFacts? pipeline) =>
            answer is { Status: ReviewCriterionStatus.Met, PipelineEvidence: { } cited }
            && !(pipeline is PipelineFacts.Read read && read.HasQuote(cited.Job, cited.Quote));

        // Code, never the model, decides the outcome (ADR 0113): anything that blocks requests changes, and a criterion
        // nobody could verify, or an issue with none, leaves the approval to a person. A criterion covered by checks
        // counts as met: it reaches here only when the checks gate passed. A verdict code had to adjust never merges
        // without a person.
        private static ReviewVerdictOutcome DeriveOutcome(
            ReviewVerdict verdict,
            SuppliedReviewFacts facts,
            bool wasAdjusted)
        {
            if (verdict.Findings.Any(finding => finding.Severity == ReviewSeverity.Blocking)
                || verdict.Tests.Assessment == ReviewTestsAssessment.Missing
                || verdict.Criteria.Any(answer => answer.Status == ReviewCriterionStatus.Unmet)
                || verdict.ScanFindings.Any(answer => answer.Disposition == ScanFindingDisposition.Blocking))
            {
                return ReviewVerdictOutcome.ChangesRequested;
            }

            // A failed scan tool's missing findings prove nothing, so it never approves on its own; it never blocks either.
            if (wasAdjusted
                || facts.Criteria.Count == 0
                || facts.DependencyScan is { HasFailedTool: true }
                || verdict.Criteria.Any(answer => answer.Status == ReviewCriterionStatus.NotVerifiable))
            {
                return ReviewVerdictOutcome.ApprovedForPerson;
            }

            return ReviewVerdictOutcome.Approved;
        }
    }

    private static ReviewVerdict WithRulesAdjusted(
        ReviewVerdict verdict,
        IReadOnlySet<string> principleIds,
        List<ReviewVerdictAdjustment> adjustments)
    {
        List<ReviewFinding> findings = [];

        for (int i = 0; i < verdict.Findings.Count; i++)
        {
            findings.Add(WithRuleAdjusted(verdict.Findings[i], $"finding {i + 1} ({verdict.Findings[i].Path})", principleIds, adjustments));
        }

        return verdict with { Findings = findings };
    }

    // The order matters: a rule dropped as uncheckable leaves a blocking rule-backed finding with no rule, which then
    // falls back to advisory.
    private static ReviewFinding WithRuleAdjusted(
        ReviewFinding finding,
        string label,
        IReadOnlySet<string> principleIds,
        List<ReviewVerdictAdjustment> adjustments)
    {
        bool ruleBacked = finding.Severity == ReviewSeverity.Blocking && RuleBackedCategories.Contains(finding.Category);
        string category = TokenOf(finding.Category);
        ReviewRule? rule = finding.Rule;

        if (ruleBacked && CitesPrinciple(rule) && CitesConvention(rule))
        {
            adjustments.Add(Adjustment(
                $"Review verdict's blocking {category} {label} cites both a principle and a convention file; the convention is dropped"));
            rule = rule! with { File = null, Quote = null };
        }

        if (CitesPrinciple(rule) && !principleIds.Contains(rule!.Principle!))
        {
            adjustments.Add(Adjustment(
                $"Review verdict's {label} cites principle '{rule.Principle}', which is not a principle id of the role; the principle is dropped"));
            rule = rule with { Principle = null };
        }

        if (CitesConvention(rule) && (string.IsNullOrWhiteSpace(rule!.File) || string.IsNullOrWhiteSpace(rule.Quote)))
        {
            adjustments.Add(Adjustment(
                $"Review verdict's {label} cites a convention without both a file and a quote; the convention is dropped"));
            rule = rule with { File = null, Quote = null };
        }

        if (!CitesPrinciple(rule) && !CitesConvention(rule))
        {
            rule = null;
        }

        ReviewSeverity severity = finding.Severity;

        if (ruleBacked && rule is null)
        {
            adjustments.Add(Adjustment($"Review verdict's blocking {category} {label} cites no rule; it is recorded advisory"));
            severity = ReviewSeverity.Advisory;
        }

        return finding with { Rule = rule, Severity = severity };
    }

    private static bool CitesPrinciple(ReviewRule? rule) => rule?.Principle is not null;

    private static bool CitesConvention(ReviewRule? rule) => rule is { File: not null } or { Quote: not null };

    private static ReviewVerdict WithCriteriaAdjusted(
        ReviewVerdict verdict,
        SuppliedReviewFacts facts,
        List<ReviewVerdictAdjustment> adjustments)
    {
        HashSet<string> supplied = [.. facts.Criteria.Select(criterion => criterion.Id)];
        HashSet<string> unknown = new(StringComparer.Ordinal);
        HashSet<string> repeated = new(StringComparer.Ordinal);
        List<ReviewCriterionAnswer> kept = [];

        foreach (ReviewCriterionAnswer answer in verdict.Criteria)
        {
            if (!supplied.Contains(answer.Id))
            {
                if (unknown.Add(answer.Id))
                {
                    adjustments.Add(Adjustment(
                        $"Review verdict answers criterion {answer.Id}, which was not supplied to the run; the answer is dropped"));
                }

                continue;
            }

            int earlier = kept.FindIndex(answered => answered.Id == answer.Id);

            if (earlier < 0)
            {
                kept.Add(answer);
                continue;
            }

            if (repeated.Add(answer.Id))
            {
                adjustments.Add(Adjustment(
                    $"Review verdict answers criterion {answer.Id} more than once; the least favourable answer is kept"));
            }

            if (Favourability(answer.Status) < Favourability(kept[earlier].Status))
            {
                kept[earlier] = answer;
            }
        }

        string[] missing = [.. facts.Criteria.Select(criterion => criterion.Id).Where(id => kept.All(answer => answer.Id != id))];

        if (missing.Length > 0)
        {
            adjustments.Add(Adjustment(
                $"Review verdict does not answer criteria {string.Join(", ", missing)}; they are recorded not_verifiable"));
            kept.AddRange(missing.Select(id => new ReviewCriterionAnswer(id, ReviewCriterionStatus.NotVerifiable, NotAnsweredEvidence)));
        }

        return verdict with { Criteria = kept };
    }

    private static int Favourability(ReviewCriterionStatus status) => status switch
    {
        ReviewCriterionStatus.Unmet => 0,
        ReviewCriterionStatus.NotVerifiable => 1,
        ReviewCriterionStatus.CoveredByChecks => 2,
        ReviewCriterionStatus.Met => 3,
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown criterion status."),
    };

    // Unlike a missing criterion, a missing scan answer gets no stand-in: code cannot judge whether the code reaches the
    // vulnerable API, so only the cap on the outcome applies. A run without scan facts supplied no id to answer.
    private static ReviewVerdict WithScanFindingsAdjusted(
        ReviewVerdict verdict,
        SuppliedReviewFacts facts,
        List<ReviewVerdictAdjustment> adjustments)
    {
        string[] suppliedIds = [.. facts.DependencyScan?.SuppliedToReview.Select(finding => finding.Id) ?? []];
        HashSet<string> supplied = new(suppliedIds, StringComparer.Ordinal);
        HashSet<string> unknown = new(StringComparer.Ordinal);
        HashSet<string> repeated = new(StringComparer.Ordinal);
        List<ReviewScanFindingAnswer> kept = [];

        foreach (ReviewScanFindingAnswer answer in verdict.ScanFindings)
        {
            if (!supplied.Contains(answer.Id))
            {
                if (unknown.Add(answer.Id))
                {
                    adjustments.Add(Adjustment(
                        $"Review verdict answers scan finding {answer.Id}, which was not supplied to the run; the answer is dropped"));
                }

                continue;
            }

            int earlier = kept.FindIndex(answered => answered.Id == answer.Id);

            if (earlier < 0)
            {
                kept.Add(answer);
                continue;
            }

            if (repeated.Add(answer.Id))
            {
                adjustments.Add(Adjustment(
                    $"Review verdict answers scan finding {answer.Id} more than once; the least favourable answer is kept"));
            }

            if (Favourability(answer.Disposition) < Favourability(kept[earlier].Disposition))
            {
                kept[earlier] = answer;
            }
        }

        string[] missing = [.. suppliedIds.Where(id => kept.All(answer => answer.Id != id))];

        if (missing.Length > 0)
        {
            adjustments.Add(Adjustment(
                $"Review verdict does not answer scan findings {string.Join(", ", missing)}; a person approves"));
        }

        string[] notSupplied = [.. facts.DependencyScan?.NotSuppliedToReview.Select(finding => finding.Id) ?? []];

        if (notSupplied.Length > 0)
        {
            adjustments.Add(Adjustment(
                $"Dependency scan findings {string.Join(", ", notSupplied)} were not supplied to the review because the cap of "
                + $"{DependencyScanFacts.MaxReviewedFindings} findings was reached; a person approves"));
        }

        return verdict with { ScanFindings = kept };
    }

    private static int Favourability(ScanFindingDisposition disposition) => disposition switch
    {
        ScanFindingDisposition.Blocking => 0,
        ScanFindingDisposition.Advisory => 1,
        ScanFindingDisposition.NotExploitable => 2,
        _ => throw new ArgumentOutOfRangeException(nameof(disposition), disposition, "Unknown scan finding disposition."),
    };

    // An adequate assessment with no covering test is kept: code cannot tell whether existing tests cover the change,
    // so only the cap on the outcome applies.
    private static ReviewVerdict WithTestsAdjusted(
        ReviewVerdict verdict,
        SuppliedReviewFacts facts,
        List<ReviewVerdictAdjustment> adjustments)
    {
        if (!facts.ProductionChangedWithoutTests || verdict.Tests.Assessment != ReviewTestsAssessment.Adequate)
        {
            return verdict;
        }

        List<string> covering = [];

        foreach (string path in verdict.Tests.CoveringTests)
        {
            if (string.IsNullOrEmpty(path) || ChangedFileClassifier.Classify(path) != ChangedFileClass.Test)
            {
                adjustments.Add(Adjustment(
                    $"Review verdict names '{path}' as a covering test, which is not a test path; the path is dropped"));
                continue;
            }

            covering.Add(path);
        }

        if (covering.Count == 0)
        {
            adjustments.Add(Adjustment(
                "Review verdict judges the tests adequate for a change to production code with no test change, but names no covering test; the assessment is kept"));
        }

        return verdict with { Tests = verdict.Tests with { CoveringTests = covering } };
    }

    private static ReviewVerdictAdjustment Adjustment(string description) => new(description);

    private static string TokenOf(ReviewCategory category) =>
        CategoryTokens.First(pair => pair.Value == category).Key;

    private static bool HasExactly(JsonObject node, string[] allowed, string[] required) =>
        node.All(property => allowed.Contains(property.Key, StringComparer.Ordinal))
        && required.All(node.ContainsKey);

    private static JsonObject? ReadObject(JsonNode? node) =>
        node is not null && node.GetValueKind() == JsonValueKind.Object ? node.AsObject() : null;

    private static JsonArray? ReadArray(JsonNode? node) =>
        node is not null && node.GetValueKind() == JsonValueKind.Array ? node.AsArray() : null;

    private static List<ReviewFinding>? ReadFindings(JsonNode? node)
    {
        if (ReadArray(node) is not { } array)
        {
            return null;
        }

        List<ReviewFinding> findings = [];

        foreach (JsonNode? entry in array)
        {
            if (ReadObject(entry) is not { } finding
                || !HasExactly(finding, FindingProperties, [PathProperty, SeverityProperty, CategoryProperty, BodyProperty])
                || VerdictQuestionsReader.ReadString(finding[PathProperty]) is not { } path
                || !TryReadLine(finding, out int? line)
                || !TryReadToken(finding[SeverityProperty], SeverityTokens, out ReviewSeverity severity)
                || ReadCategory(finding[CategoryProperty]) is not { } category
                || !TryReadRule(finding, out ReviewRule? rule)
                || VerdictQuestionsReader.ReadString(finding[BodyProperty]) is not { Length: > 0 } body)
            {
                return null;
            }

            findings.Add(new ReviewFinding(path, line, severity, category, rule, body));
        }

        return findings;
    }

    private static bool TryReadLine(JsonObject finding, out int? line)
    {
        line = null;

        if (!finding.ContainsKey(LineProperty))
        {
            return true;
        }

        if (finding[LineProperty] is not JsonValue value
            || value.GetValueKind() != JsonValueKind.Number
            || !value.TryGetValue(out int number)
            || number < 1)
        {
            return false;
        }

        line = number;
        return true;
    }

    private static bool TryReadRule(JsonObject finding, out ReviewRule? rule)
    {
        rule = null;

        if (!finding.ContainsKey(RuleProperty))
        {
            return true;
        }

        if (ReadObject(finding[RuleProperty]) is not { } node || !HasExactly(node, RuleProperties, []))
        {
            return false;
        }

        string? principle = null;
        string? file = null;
        string? quote = null;

        if ((node.ContainsKey(PrincipleProperty) && (principle = VerdictQuestionsReader.ReadString(node[PrincipleProperty])) is null)
            || (node.ContainsKey(FileProperty) && (file = VerdictQuestionsReader.ReadString(node[FileProperty])) is null)
            || (node.ContainsKey(QuoteProperty) && (quote = VerdictQuestionsReader.ReadString(node[QuoteProperty])) is null))
        {
            return false;
        }

        rule = new ReviewRule(principle, file, quote);
        return true;
    }

    private static List<ReviewDimension>? ReadDimensions(
        JsonNode? node,
        IReadOnlyList<ReviewFinding> findings,
        IReadOnlyList<ReviewCriterionAnswer> criteria)
    {
        string[] keys = [.. CategoryTokens.Select(pair => pair.Key)];

        if (ReadObject(node) is not { } dimensions || !HasExactly(dimensions, keys, keys))
        {
            return null;
        }

        List<ReviewDimension> read = [];

        foreach (KeyValuePair<string, ReviewCategory> category in CategoryTokens)
        {
            if (ReadObject(dimensions[category.Key]) is not { } dimension
                || !HasExactly(dimension, DimensionProperties, DimensionProperties)
                || !TryReadToken(dimension[StatusProperty], DimensionAnswerTokens, out ReviewDimensionAnswer answer)
                || VerdictQuestionsReader.ReadString(dimension[NoteProperty]) is not { } note)
            {
                return null;
            }

            read.Add(new ReviewDimension(category.Value, DimensionStatus(category.Value, answer, findings, criteria), note));
        }

        return read;
    }

    // Whether a dimension has findings is a fact code computes, so the reviewer's answer cannot contradict it. An unmet
    // criterion is the criteria dimension's finding even without a finding filed in that category.
    private static ReviewDimensionStatus DimensionStatus(
        ReviewCategory category,
        ReviewDimensionAnswer answer,
        IReadOnlyList<ReviewFinding> findings,
        IReadOnlyList<ReviewCriterionAnswer> criteria)
    {
        bool hasFinding = findings.Any(finding => finding.Category == category)
            || (category == ReviewCategory.Criteria
                && criteria.Any(criterion => criterion.Status == ReviewCriterionStatus.Unmet));

        if (hasFinding)
        {
            return ReviewDimensionStatus.Findings;
        }

        return answer == ReviewDimensionAnswer.Checked ? ReviewDimensionStatus.Clear : ReviewDimensionStatus.NotApplicable;
    }

    private static List<ReviewCriterionAnswer>? ReadCriteria(JsonNode? node)
    {
        if (ReadArray(node) is not { } array)
        {
            return null;
        }

        List<ReviewCriterionAnswer> answers = [];

        foreach (JsonNode? entry in array)
        {
            if (ReadObject(entry) is not { } answer
                || !HasExactly(answer, CriterionProperties, CriterionRequiredProperties)
                || VerdictQuestionsReader.ReadString(answer[IdProperty]) is not { } id
                || !CriterionId().IsMatch(id)
                || !TryReadToken(answer[StatusProperty], CriterionStatusTokens, out ReviewCriterionStatus status)
                || VerdictQuestionsReader.ReadString(answer[EvidenceProperty]) is not { } evidence
                || !TryReadPipelineEvidence(answer[PipelineEvidenceProperty], out ReviewPipelineEvidence? pipelineEvidence))
            {
                return null;
            }

            answers.Add(new ReviewCriterionAnswer(id, status, evidence, pipelineEvidence));
        }

        return answers;
    }

    // The property is optional: absent reads as no evidence, and anything present must be a whole job-and-quote object.
    private static bool TryReadPipelineEvidence(JsonNode? node, out ReviewPipelineEvidence? evidence)
    {
        evidence = null;

        if (node is null)
        {
            return true;
        }

        if (ReadObject(node) is not { } cited
            || !HasExactly(cited, PipelineEvidenceProperties, PipelineEvidenceProperties)
            || VerdictQuestionsReader.ReadString(cited[JobProperty]) is not { } job
            || VerdictQuestionsReader.ReadString(cited[QuoteProperty]) is not { } quote)
        {
            return false;
        }

        evidence = new ReviewPipelineEvidence(job, quote);
        return true;
    }

    private static List<ReviewScanFindingAnswer>? ReadScanFindings(JsonNode? node)
    {
        if (ReadArray(node) is not { } array)
        {
            return null;
        }

        List<ReviewScanFindingAnswer> answers = [];

        foreach (JsonNode? entry in array)
        {
            if (ReadObject(entry) is not { } answer
                || !HasExactly(answer, ScanFindingProperties, ScanFindingProperties)
                || VerdictQuestionsReader.ReadString(answer[IdProperty]) is not { } id
                || !ScanFindingId().IsMatch(id)
                || !TryReadToken(answer[DispositionProperty], DispositionTokens, out ScanFindingDisposition disposition)
                || VerdictQuestionsReader.ReadString(answer[EvidenceProperty]) is not { } evidence)
            {
                return null;
            }

            answers.Add(new ReviewScanFindingAnswer(id, disposition, evidence));
        }

        return answers;
    }

    private static ReviewTests? ReadTests(JsonNode? node)
    {
        if (ReadObject(node) is not { } tests
            || !HasExactly(tests, TestsProperties, TestsProperties)
            || !TryReadToken(tests[AssessmentProperty], AssessmentTokens, out ReviewTestsAssessment assessment)
            || VerdictQuestionsReader.ReadString(tests[ReasonProperty]) is not { } reason
            || ReadArray(tests[CoveringTestsProperty]) is not { } covering)
        {
            return null;
        }

        List<string> paths = [];

        foreach (JsonNode? entry in covering)
        {
            if (VerdictQuestionsReader.ReadString(entry) is not { } path)
            {
                return null;
            }

            paths.Add(path);
        }

        return new ReviewTests(assessment, reason, paths);
    }

    private static ReviewCategory? ReadCategory(JsonNode? node)
    {
        string? token = VerdictQuestionsReader.ReadString(node);

        foreach (KeyValuePair<string, ReviewCategory> pair in CategoryTokens)
        {
            if (string.Equals(pair.Key, token, StringComparison.Ordinal))
            {
                return pair.Value;
            }
        }

        return null;
    }

    private static bool TryReadToken<T>(JsonNode? node, IReadOnlyDictionary<string, T> tokens, out T value)
        where T : struct
    {
        if (VerdictQuestionsReader.ReadString(node) is { } token && tokens.TryGetValue(token, out value))
        {
            return true;
        }

        value = default;
        return false;
    }

    // Anchored by `$` in .NET, which also matches before a final newline; `\z` keeps "AC1\n" out.
    [GeneratedRegex(@"^AC[0-9]+\z", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex CriterionId();

    [GeneratedRegex(@"^SF[0-9]+\z", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ScanFindingId();
}

/// <summary>
/// Records a review verdict that matches the schema's shape as <see cref="RunVerdictStatus.Done"/>. Its checks against
/// the run's facts and its outcome come from <see cref="ReviewVerdict.CheckAgainst"/> at resolution (ADR 0113).
/// </summary>
internal sealed class ReviewVerdictParser : IWorkerVerdictParser
{
    public WorkerRole Role => WorkerRole.Review;

    public RunVerdict Parse(JsonObject structuredOutput) =>
        ReviewVerdict.TryParse(structuredOutput) is { } verdict ? RunVerdict.Done(verdict.Friction) : RunVerdict.Invalid();
}
