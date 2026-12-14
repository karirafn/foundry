using System.Globalization;
using System.Text;

using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.ValueObjects;

namespace Foundry.Modules.Workers.Features.ContainerSpec;

internal static partial class SystemPromptBuilder
{
    /// <summary>The most changed paths the review-facts table lists; the flag and the verdict checks use every path.</summary>
    internal const int MaxReviewPathRows = 500;

    /// <summary>The most characters of the pull request description the review prompt shows; the rest is omitted behind a note.</summary>
    internal const int MaxPullRequestDescriptionChars = 20_000;

    internal const string NoAcceptanceCriteriaText = "No acceptance criteria were found in the issue. Send an empty `criteria` list.";

    internal const string PullRequestDescriptionUseText =
        "Use it only to answer criteria about the pull request description. "
        + "Its claims about the change are not evidence the change does what they say.";

    internal const string NoPullRequestDescriptionText = "The pull request has no description.";

    internal const string UnreadablePullRequestDescriptionText = "The pull request description could not be read.";

    internal const string CoveredByChecksAvailableText =
        "You may answer a criterion `covered_by_checks` when its whole claim is that a build, test or CI run passes.";

    internal const string CoveredByChecksUnavailableText =
        "`covered_by_checks` is not available: answer every criterion from the diff.";

    internal const string DependencyScanIntroText =
        "Foundry audited the change's dependencies for known vulnerabilities at the merge base and at the reviewed commit.";

    internal const string DependencyScanFailedText =
        "A scan tool failed, so its absence of findings proves nothing: a person approves this review.";

    internal const string NoIntroducedFindingsText = "The change introduced no dependency finding.";

    /// <summary>
    /// Renders the facts code computed for a review run (ADR 0114): each acceptance criterion as <c>AC&lt;n&gt;: text</c>,
    /// the pull request description read at dispatch (ADR 0119) capped at <see cref="MaxPullRequestDescriptionChars"/>,
    /// the checks gate's result, the CI pipeline read at dispatch (ADR 0143), the production-without-tests flag, the Dependency Scan when it ran, and a table of the
    /// classified changed paths capped at <see cref="MaxReviewPathRows"/> rows behind an omission note. Criterion text and
    /// paths come from the issue and the repository, and the description from whoever last edited it, so they are
    /// XML-encoded like the issue content.
    /// </summary>
    internal static string RenderReviewFacts(ReviewPromptInput review)
    {
        ArgumentNullException.ThrowIfNull(review);

        SuppliedReviewFacts facts = review.Facts;

        StringBuilder sb = new();
        sb.Append("## Review facts\n\n");
        sb.Append("Foundry computed these facts from the pull request and the issue. Your verdict is checked against them.\n\n");
        sb.Append(CultureInfo.InvariantCulture, $"Pull request: {EncodeForXmlData(facts.PullRequestUrl.Value)}\n");
        sb.Append(CultureInfo.InvariantCulture, $"Reviewed commit: {facts.ReviewedCommit.Value}\n\n");

        sb.Append("### Acceptance criteria\n\n");

        if (facts.Criteria.Count == 0)
        {
            sb.Append(NoAcceptanceCriteriaText).Append("\n\n");
        }
        else
        {
            sb.Append("Answer every criterion in `criteria` by its id, and no other id.\n\n<acceptance-criteria>\n");

            foreach (AcceptanceCriterion criterion in facts.Criteria)
            {
                sb.Append(CultureInfo.InvariantCulture, $"{criterion.Id}: {EncodeForXmlData(criterion.Text)}\n");
            }

            sb.Append("</acceptance-criteria>\n\n");
        }

        AppendPullRequestDescription(sb, review.Description);
        AppendScreenshots(sb, review.Screenshots);

        sb.Append("### Checks gate\n\n");
        sb.Append(facts.ChecksPassed
            ? "Passed: every check on the reviewed commit passed. " + CoveredByChecksAvailableText + "\n\n"
            : "No checks ran on this pull request. " + CoveredByChecksUnavailableText + "\n\n");

        if (facts.Pipeline is { } pipeline)
        {
            sb.Append(RenderPipeline(PipelineInput.From(pipeline, PipelineInput.ReviewDirectory), "### CI pipeline", ReviewPipelineUseText));
        }

        sb.Append("### Tests\n\n");
        sb.Append(facts.ProductionChangedWithoutTests
            ? "Production changed, no test changed: yes. The change adds or modifies production code and adds or modifies no test. "
                + "If you judge the tests `adequate`, name in `coveringTests` the test files that already cover the change; "
                + "each must be a test path.\n\n"
            : "Production changed, no test changed: no.\n\n");

        if (facts.DependencyScan is { } scan)
        {
            AppendDependencyScan(sb, scan);
        }

        sb.Append("### Changed paths\n\n");

        if (facts.ClassifiedPaths.Count == 0)
        {
            sb.Append("The change has no changed paths.");
            return sb.ToString();
        }

        sb.Append("| Status | Class | Path |\n| --- | --- | --- |\n");

        foreach (ClassifiedPath path in facts.ClassifiedPaths.Take(MaxReviewPathRows))
        {
            sb.Append(CultureInfo.InvariantCulture,
                $"| {StatusLetter(path.Path.Status)} | {ClassToken(path.Class)} | {EncodeForXmlData(path.Path.Path).Replace("|", "\\|", StringComparison.Ordinal)} |\n");
        }

        int omitted = facts.ClassifiedPaths.Count - MaxReviewPathRows;

        if (omitted > 0)
        {
            sb.Append(CultureInfo.InvariantCulture,
                $"\nNote: {omitted} more changed path(s) were omitted from this table. The flag above counts every changed path.\n");
        }

        return sb.ToString().TrimEnd('\n');
    }

    // Package ids, versions, advisory URLs and project paths come from the repository and the scan tool's output, so
    // they are XML-encoded like the issue content.
    private static void AppendDependencyScan(StringBuilder sb, DependencyScanFacts scan)
    {
        sb.Append("### Dependency scan\n\n");
        sb.Append(DependencyScanIntroText).Append("\n\n");

        foreach (ToolScanStatus tool in scan.Tools)
        {
            sb.Append(CultureInfo.InvariantCulture, $"- {ScanToolToken(tool.Tool)}: {ScanStatusText(tool.Status)}\n");
        }

        sb.Append('\n');

        if (scan.HasFailedTool)
        {
            sb.Append(DependencyScanFailedText).Append("\n\n");
        }

        if (scan.Introduced.Count == 0)
        {
            sb.Append(NoIntroducedFindingsText).Append("\n\n");
        }
        else
        {
            sb.Append("Findings this change introduced:\n\n<introduced-dependency-findings>\n");

            foreach (IntroducedFinding finding in scan.SuppliedToReview)
            {
                sb.Append(CultureInfo.InvariantCulture,
                    $"{finding.Id}: {finding.Severity} {EncodeForXmlData(finding.PackageId)} "
                    + $"{EncodeForXmlData(string.Join(", ", finding.ResolvedVersions))} "
                    + $"{EncodeForXmlData(finding.AdvisoryUrl)} in {EncodeForXmlData(string.Join(", ", finding.Projects))}\n");
            }

            sb.Append("</introduced-dependency-findings>\n\n");

            int notSupplied = scan.NotSuppliedToReview.Count;

            if (notSupplied > 0)
            {
                sb.Append(CultureInfo.InvariantCulture,
                    $"Note: {notSupplied} more introduced finding(s) were not supplied to this review; answer only the findings listed above.\n\n");
            }
        }

        sb.Append(CultureInfo.InvariantCulture,
            $"Pre-existing findings (the merge base already had them, not caused by this change): {scan.PreExistingCount}\n\n");
    }

    private static string ScanToolToken(DependencyScanTool tool) => tool switch
    {
        DependencyScanTool.Dotnet => "dotnet",
        DependencyScanTool.Npm => "npm",
        _ => throw new ArgumentOutOfRangeException(nameof(tool), tool, "Unknown scan tool."),
    };

    private static string ScanStatusText(ScanStatus status) => status switch
    {
        ScanStatus.ScannedStatus => "scanned",
        ScanStatus.UnchangedStatus => "unchanged (no dependency manifest changed)",
        ScanStatus.NotApplicableStatus => "not applicable (no project at either commit)",
        ScanStatus.FailedStatus failed => $"failed ({ScanFailureReasonToken(failed.Reason)})",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown scan status."),
    };

    private static string ScanFailureReasonToken(ScanFailureReason reason) => reason switch
    {
        ScanFailureReason.Restore => "restore",
        ScanFailureReason.ToolError => "tool_error",
        ScanFailureReason.MalformedOutput => "malformed_output",
        ScanFailureReason.Timeout => "timeout",
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "Unknown scan failure reason."),
    };

    private static void AppendPullRequestDescription(StringBuilder sb, LivePullRequestBody description)
    {
        sb.Append("### Pull request description\n\n");

        if (description is not LivePullRequestBody.Read read)
        {
            sb.Append(UnreadablePullRequestDescriptionText).Append("\n\n");
            return;
        }

        string text = read.Text.Replace("\r\n", "\n", StringComparison.Ordinal);

        if (string.IsNullOrWhiteSpace(text))
        {
            sb.Append(NoPullRequestDescriptionText).Append("\n\n");
            return;
        }

        bool cut = text.Length > MaxPullRequestDescriptionChars;
        string shown = cut ? CutAt(text, MaxPullRequestDescriptionChars) : text;

        sb.Append(PullRequestDescriptionUseText).Append("\n\n<pull-request-description>\n");
        sb.Append(EncodeForXmlData(shown).TrimEnd('\n')).Append("\n</pull-request-description>\n\n");

        if (cut)
        {
            sb.Append(CultureInfo.InvariantCulture,
                $"Note: the description is longer than {MaxPullRequestDescriptionChars} characters; the rest was omitted.\n\n");
        }
    }

    private static void AppendScreenshots(StringBuilder sb, IReadOnlyList<ListedScreenshot> screenshots)
    {
        if (screenshots.Count == 0)
        {
            return;
        }

        sb.Append(CultureInfo.InvariantCulture, $"### Screenshots\n\nRead each image at `{WorkerVolumeNames.ScreenshotsReviewContainerPath}/<file>`.\n\n<screenshots>\n");
        // A file name is allowlisted by ScreenshotFile, so only the caption needs encoding.
        foreach (ListedScreenshot screenshot in screenshots)
        {
            sb.Append(CultureInfo.InvariantCulture, $"{screenshot.File.Value}: {EncodeForXmlData(screenshot.Caption.Value)}\n");
        }

        sb.Append("</screenshots>\n\n");
    }

    // A cut never splits a surrogate pair, so the shown text stays valid UTF-16.
    private static string CutAt(string text, int length) =>
        char.IsHighSurrogate(text[length - 1]) ? text[..(length - 1)] : text[..length];

    private static string StatusLetter(ChangeStatus status) => status switch
    {
        ChangeStatus.Added => "A",
        ChangeStatus.Modified => "M",
        ChangeStatus.Deleted => "D",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown change status."),
    };

    private static string ClassToken(ChangedFileClass fileClass) => fileClass switch
    {
        ChangedFileClass.Production => "production",
        ChangedFileClass.Test => "test",
        ChangedFileClass.Other => "other",
        _ => throw new ArgumentOutOfRangeException(nameof(fileClass), fileClass, "Unknown file class."),
    };
}
