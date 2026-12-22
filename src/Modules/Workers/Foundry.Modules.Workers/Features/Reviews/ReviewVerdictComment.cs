using System.Globalization;
using System.Text;

using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Verdicts;
using Foundry.Shared.Markdown;

namespace Foundry.Modules.Workers.Features.Reviews;

/// <summary>
/// The one comment a review run posts on its pull request (ADR 0113): an alert chosen by the outcome, the
/// adjustments code made to the verdict, the blocking findings and unmet criteria in view, and everything else collapsed.
/// </summary>
internal static class ReviewVerdictComment
{
    // GitHub rejects a comment body over 65,536 characters; the margin leaves room for provider-side expansion.
    private const int MaxLength = 60_000;

    private const int ShortShaLength = 7;

    public static string Compose(RecordedReviewVerdict verdict) => Compose(verdict, []);

    /// <summary>
    /// The comment for a review whose <paramref name="postedInline"/> findings were already posted on their lines: the
    /// headline still counts every finding, and the lists hold only the rest.
    /// </summary>
    public static string Compose(RecordedReviewVerdict verdict, IReadOnlyCollection<ReviewFinding> postedInline) =>
        Compose(verdict, postedInline, null);

    /// <summary>
    /// The comment for a review that also ran a dependency scan: blocking scan answers join the Blocking list, which
    /// is never shed, and the scan's facts and answers go in a collapsed block shed with the other details.
    /// </summary>
    public static string Compose(
        RecordedReviewVerdict verdict,
        IReadOnlyCollection<ReviewFinding> postedInline,
        DependencyScanFacts? dependencyScan) =>
        Compose(verdict, postedInline, dependencyScan, null);

    /// <summary>
    /// The comment for a review of a commit whose checks Foundry ran and passed (ADR 0146): a line naming
    /// <paramref name="foundryChecksPassedCommit"/> stands before the footer and is never shed, so the pull request
    /// says why Foundry considers it tested. Without it the comment is unchanged.
    /// </summary>
    public static string Compose(
        RecordedReviewVerdict verdict,
        IReadOnlyCollection<ReviewFinding> postedInline,
        DependencyScanFacts? dependencyScan,
        string? foundryChecksPassedCommit)
    {
        ArgumentNullException.ThrowIfNull(verdict);
        ArgumentNullException.ThrowIfNull(postedInline);

        string? checksLine = foundryChecksPassedCommit is null
            ? null
            : $"Checks run by Foundry: passed on {ModelMarkdown.CodeSpan(ShortSha(foundryChecksPassedCommit))}.";

        // The approval's own comment already holds its findings; a carried one only says why it still applies.
        if (verdict.CarriedFrom is { } carriedFrom)
        {
            string carried = $"Approval carried to `{ShortSha(verdict.ReviewedCommit)}`: the change is unchanged since the review of `{ShortSha(carriedFrom.ReviewedCommit)}`.";
            return checksLine is null ? carried : $"{carried}\n\n{checksLine}";
        }

        Counts counts = new(
            verdict.Findings.Count(finding => finding.Severity == ReviewSeverity.Blocking),
            verdict.Findings.Count(finding => finding.Severity == ReviewSeverity.Advisory),
            verdict.Findings.Count(postedInline.Contains));
        ReviewFinding[] remaining = [.. verdict.Findings.Where(finding => !postedInline.Contains(finding))];
        ReviewFinding[] blocking = [.. remaining.Where(finding => finding.Severity == ReviewSeverity.Blocking)];
        ReviewFinding[] advisory = [.. remaining.Where(finding => finding.Severity == ReviewSeverity.Advisory)];
        ScanBlocking[] scanBlocking = BlockingScanAnswers(verdict, dependencyScan);

        // Shed what a reader needs least first: advisory findings, then the collapsed evidence and tests, then blocking
        // findings from the end of the list. The alert, the adjustments and the criteria-not-met list are always
        // kept.
        string comment = Render(verdict, dependencyScan, scanBlocking, counts, blocking, advisory, blocking.Length, advisory.Length, includeDetails: true, checksLine);
        for (int shown = advisory.Length - 1; comment.Length > MaxLength && shown >= 0; shown--)
        {
            comment = Render(verdict, dependencyScan, scanBlocking, counts, blocking, advisory, blocking.Length, shown, includeDetails: true, checksLine);
        }

        if (comment.Length > MaxLength)
        {
            comment = Render(verdict, dependencyScan, scanBlocking, counts, blocking, advisory, blocking.Length, 0, includeDetails: false, checksLine);
        }

        for (int shown = blocking.Length - 1; comment.Length > MaxLength && shown >= 0; shown--)
        {
            comment = Render(verdict, dependencyScan, scanBlocking, counts, blocking, advisory, shown, 0, includeDetails: false, checksLine);
        }

        return comment;
    }

    /// <summary>A finding's inline comment: the same text as its line in the summary comment, without the location.</summary>
    public static string InlineBody(ReviewFinding finding)
    {
        ArgumentNullException.ThrowIfNull(finding);
        return FindingText(finding);
    }

    /// <summary>The body of the GitHub review that carries the inline findings; the verdict follows in its own comment.</summary>
    public static string InlineReviewSummary(RecordedReviewVerdict verdict, int inlineCount)
    {
        ArgumentNullException.ThrowIfNull(verdict);
        return $"{FindingCount(inlineCount)} from the review of {ModelMarkdown.CodeSpan(ShortSha(verdict.ReviewedCommit))}; the verdict follows in a separate comment.";
    }

    private static string Render(
        RecordedReviewVerdict verdict,
        DependencyScanFacts? dependencyScan,
        ScanBlocking[] scanBlocking,
        Counts counts,
        ReviewFinding[] blocking,
        ReviewFinding[] advisory,
        int blockingShown,
        int advisoryShown,
        bool includeDetails,
        string? checksLine)
    {
        StringBuilder body = new();
        AppendAlert(body, verdict, counts.Blocking, counts.Advisory);
        AppendAdjustments(body, verdict);

        if (counts.Inline > 0)
        {
            body.Append('\n').Append('_').Append(FindingCount(counts.Inline))
                .Append(counts.Inline == 1 ? " is" : " are").Append(" posted inline on the changed lines._\n");
        }

        if (blocking.Length > 0 || scanBlocking.Length > 0)
        {
            body.Append('\n').Append("**Blocking**\n");
            AppendFindings(body, blocking, blockingShown);
            foreach (ScanBlocking line in scanBlocking)
            {
                body.Append("- ").Append(line.Finding.Id).Append(' ').Append(PackageVersionsUrl(line.Finding)).Append(": ")
                    .Append(ModelMarkdown.Inline(OneLine(line.Answer.Evidence))).Append('\n');
            }
        }

        ReviewCriterionAnswer[] notMet =
        [
            .. verdict.Criteria.Where(answer =>
                answer.Status is not (ReviewCriterionStatus.Met or ReviewCriterionStatus.CoveredByChecks)),
        ];
        if (notMet.Length > 0)
        {
            body.Append('\n').Append("**Criteria not met**\n");
            foreach (ReviewCriterionAnswer answer in notMet)
            {
                body.Append("- ").Append(ModelMarkdown.Inline(answer.Id)).Append(": ").Append(StatusText(answer.Status)).Append('\n');
            }
        }

        if (advisory.Length > 0)
        {
            body.Append('\n').Append("<details><summary>Advisory findings (").Append(advisory.Length).Append(")</summary>\n\n");
            AppendFindings(body, advisory, advisoryShown);
            body.Append("\n</details>\n");
        }

        if (includeDetails)
        {
            AppendDetails(body, verdict, dependencyScan);
        }
        else
        {
            body.Append('\n').Append("_Criteria evidence and the tests assessment are omitted for length._\n");
        }

        if (checksLine is not null)
        {
            body.Append('\n').Append(checksLine).Append('\n');
        }

        body.Append('\n').Append("_Reviewed ").Append(ModelMarkdown.CodeSpan(ShortSha(verdict.ReviewedCommit))).Append("._");
        return body.ToString();
    }

    // GitHub recognises an alert's tag only when it stands alone on the blockquote's first line.
    private static void AppendAlert(StringBuilder body, RecordedReviewVerdict verdict, int blockingCount, int advisoryCount)
    {
        (string tag, string headline) = verdict.Outcome switch
        {
            ReviewVerdictOutcome.Approved => ("TIP", "Approved"),
            ReviewVerdictOutcome.ApprovedForPerson => ("WARNING", "Approved, a person should check"),
            ReviewVerdictOutcome.ChangesRequested => ("CAUTION", "Changes requested"),
            _ => throw new ArgumentOutOfRangeException(nameof(verdict), verdict.Outcome, "Unknown review outcome."),
        };
        string counts = blockingCount + advisoryCount == 0
            ? "No findings"
            : $"{blockingCount} blocking, {advisoryCount} advisory";

        body.Append("> [!").Append(tag).Append("]\n");
        body.Append("> **").Append(headline).Append("**: ").Append(counts).Append('\n');
        body.Append("> ").Append(ModelMarkdown.Inline(OneLine(verdict.Summary))).Append('\n');
    }

    private static void AppendAdjustments(StringBuilder body, RecordedReviewVerdict verdict)
    {
        if (verdict.Adjustments.Count == 0)
        {
            return;
        }

        body.Append('\n').Append("**Adjusted by code**\n");
        foreach (ReviewVerdictAdjustment adjustment in verdict.Adjustments)
        {
            body.Append("- ").Append(ModelMarkdown.Inline(OneLine(adjustment.Description))).Append('\n');
        }
    }

    private static void AppendFindings(StringBuilder body, ReviewFinding[] findings, int shown)
    {
        foreach (ReviewFinding finding in findings.Take(shown))
        {
            body.Append("- ").Append(FindingLine(finding)).Append('\n');
        }

        if (shown < findings.Length)
        {
            body.Append("- _").Append(findings.Length - shown).Append(" more omitted._\n");
        }
    }

    // GitLab renders Markdown inside <details> only when blank lines surround its body.
    private static void AppendDetails(StringBuilder body, RecordedReviewVerdict verdict, DependencyScanFacts? dependencyScan)
    {
        if (verdict.Criteria.Count > 0)
        {
            body.Append('\n').Append("<details><summary>Criteria evidence</summary>\n\n");
            foreach (ReviewCriterionAnswer answer in verdict.Criteria)
            {
                body.Append("- ").Append(ModelMarkdown.Inline(answer.Id)).Append(" (").Append(StatusText(answer.Status)).Append(')');
                if (!string.IsNullOrWhiteSpace(answer.Evidence))
                {
                    body.Append(": ").Append(ModelMarkdown.Inline(OneLine(answer.Evidence)));
                }

                body.Append('\n');
            }

            body.Append("\n</details>\n");
        }

        if (dependencyScan is not null)
        {
            AppendDependencyScan(body, verdict, dependencyScan);
        }

        body.Append('\n').Append("<details><summary>Tests: ").Append(AssessmentText(verdict.Tests.Assessment)).Append("</summary>\n\n");
        if (!string.IsNullOrWhiteSpace(verdict.Tests.Reason))
        {
            body.Append(ModelMarkdown.Inline(OneLine(verdict.Tests.Reason))).Append('\n');
        }

        body.Append("\n</details>\n");
    }

    private static void AppendDependencyScan(StringBuilder body, RecordedReviewVerdict verdict, DependencyScanFacts scan)
    {
        body.Append('\n').Append("<details><summary>Dependency scan</summary>\n\n");
        foreach (ToolScanStatus tool in scan.Tools)
        {
            body.Append("- ").Append(ScanToolToken(tool.Tool)).Append(": ").Append(ScanStatusText(tool.Status)).Append('\n');
        }

        HashSet<int> notSupplied = [.. scan.NotSuppliedToReview.Select(finding => finding.Number)];

        foreach (IntroducedFinding finding in scan.Introduced)
        {
            ReviewScanFindingAnswer? answer = verdict.ScanFindings.FirstOrDefault(candidate => candidate.Id == finding.Id);
            string severity = finding.Severity.ToString().ToLowerInvariant();
            body.Append("- ").Append(finding.Id).Append(" (").Append(severity).Append(", ")
                .Append(answer is not null ? DispositionText(answer.Disposition) : notSupplied.Contains(finding.Number) ? "not supplied to review" : "not answered").Append(") ")
                .Append(PackageVersionsUrl(finding));
            if (answer is not null && !string.IsNullOrWhiteSpace(answer.Evidence))
            {
                body.Append(": ").Append(ModelMarkdown.Inline(OneLine(answer.Evidence)));
            }

            body.Append('\n');
        }

        body.Append(CultureInfo.InvariantCulture, $"- {scan.PreExistingCount} pre-existing findings, not caused by this change\n");
        body.Append("\n</details>\n");
    }

    private static ScanBlocking[] BlockingScanAnswers(RecordedReviewVerdict verdict, DependencyScanFacts? dependencyScan)
    {
        if (dependencyScan is null)
        {
            return [];
        }

        List<ScanBlocking> lines = [];
        foreach (ReviewScanFindingAnswer answer in verdict.ScanFindings.Where(a => a.Disposition == ScanFindingDisposition.Blocking))
        {
            if (dependencyScan.Introduced.FirstOrDefault(finding => finding.Id == answer.Id) is { } introduced)
            {
                lines.Add(new ScanBlocking(answer, introduced));
            }
        }

        return [.. lines.OrderBy(line => line.Finding.Number)];
    }

    private static string PackageVersionsUrl(IntroducedFinding finding) =>
        ModelMarkdown.Inline(OneLine($"{finding.PackageId} {string.Join(", ", finding.ResolvedVersions)} {finding.AdvisoryUrl}"));

    private static string ScanToolToken(DependencyScanTool tool) => tool switch
    {
        DependencyScanTool.Dotnet => "dotnet",
        DependencyScanTool.Npm => "npm",
        _ => throw new ArgumentOutOfRangeException(nameof(tool), tool, "Unknown scan tool."),
    };

    private static string ScanStatusText(ScanStatus status) => status switch
    {
        ScanStatus.ScannedStatus => "scanned",
        ScanStatus.UnchangedStatus => "dependencies unchanged",
        ScanStatus.NotApplicableStatus => "not applicable",
        ScanStatus.FailedStatus failed => $"failed ({FailureReasonToken(failed.Reason)})",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown scan status."),
    };

    private static string FailureReasonToken(ScanFailureReason reason) => reason switch
    {
        ScanFailureReason.Restore => "restore",
        ScanFailureReason.ToolError => "tool_error",
        ScanFailureReason.MalformedOutput => "malformed_output",
        ScanFailureReason.Timeout => "timeout",
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "Unknown scan failure reason."),
    };

    private static string DispositionText(ScanFindingDisposition disposition) => disposition switch
    {
        ScanFindingDisposition.Blocking => "blocking",
        ScanFindingDisposition.Advisory => "advisory",
        ScanFindingDisposition.NotExploitable => "not_exploitable",
        _ => throw new ArgumentOutOfRangeException(nameof(disposition), disposition, "Unknown scan finding disposition."),
    };

    /// <summary>A finding as one line: its location, its body, and its category with the rule it cites.</summary>
    /// <remarks>
    /// A convention citation shows only its file: the verbatim quote is uncapped and may span lines, and stays on the
    /// run's recorded verdict.
    /// </remarks>
    private static string FindingLine(ReviewFinding finding)
    {
        string location = finding.Line is { } line ? $"{finding.Path}:{line}" : finding.Path;
        return $"{ModelMarkdown.CodeSpan(OneLine(location))}: {FindingText(finding)}";
    }

    private static string FindingText(ReviewFinding finding)
    {
        string category = ReviewVerdict.CategoryTokens.First(pair => pair.Value == finding.Category).Key;
        string? rule = finding.Rule switch
        {
            { Principle: { Length: > 0 } principle } => principle,
            { File: { Length: > 0 } file } => file,
            _ => null,
        };
        string suffix = rule is null ? category : $"{category} · {ModelMarkdown.Inline(OneLine(rule))}";

        return $"{ModelMarkdown.Inline(OneLine(finding.Body))} ({suffix})";
    }

    private static string FindingCount(int count) => count == 1 ? "1 finding" : $"{count} findings";

    private static string StatusText(ReviewCriterionStatus status) => status switch
    {
        ReviewCriterionStatus.Met => "met",
        ReviewCriterionStatus.Unmet => "unmet",
        ReviewCriterionStatus.NotVerifiable => "not verifiable",
        ReviewCriterionStatus.CoveredByChecks => "covered by checks",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown criterion status."),
    };

    private static string AssessmentText(ReviewTestsAssessment assessment) => assessment switch
    {
        ReviewTestsAssessment.Adequate => "adequate",
        ReviewTestsAssessment.Missing => "missing",
        ReviewTestsAssessment.NotNeeded => "not needed",
        _ => throw new ArgumentOutOfRangeException(nameof(assessment), assessment, "Unknown tests assessment."),
    };

    private static string OneLine(string text) => text.Trim().ReplaceLineEndings(" ");

    private static string ShortSha(string commit) => commit.Length > ShortShaLength ? commit[..ShortShaLength] : commit;

    private sealed record ScanBlocking(ReviewScanFindingAnswer Answer, IntroducedFinding Finding);

    private sealed record Counts(int Blocking, int Advisory, int Inline);
}
