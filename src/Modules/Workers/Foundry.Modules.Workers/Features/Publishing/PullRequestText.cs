using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Runs;
using Foundry.Shared.Markdown;

namespace Foundry.Modules.Workers.Features.Publishing;

/// <summary>The kind of change a pull request carries; it picks the conventional-commit type of the title.</summary>
internal enum PullRequestKind
{
    Feature,
    Bug,
    Refactor,
    Documentation,
    Unclassified,
}

/// <summary>
/// The title and body of the pull request Foundry opens for a published run (ADR 0100). Code writes them from the
/// verdict's scrubbed <see cref="PullRequestSummary"/> and <see cref="PullRequestDescription"/>, falling back to the
/// issue title and the run's commit subjects when either is missing.
/// </summary>
internal sealed partial record PullRequestText(string Title, string Body)
{
    /// <summary>The body when neither a description nor any commit subject is available.</summary>
    internal const string NoChangesListedSentence = "This pull request carries the changes a Foundry worker run made for the issue.";

    private const string Ellipsis = "…";

    private const string ImplementationNotesSummary = "Implementation notes";

    internal const string MissingScreenshotsLine = "Screenshots were required but none were attached.";
    internal const string ScreenshotsSkippedPrefix = "Screenshots were not taken: ";
    internal const string NotRecordedPrefix = "Not recorded: ";
    internal const string RequiredByTheIssueLabel = "**Required by the issue**";

    public static PullRequestText Build(
        PullRequestKind kind,
        PullRequestSummary? summary,
        PullRequestDescription? description,
        string issueTitle,
        int issueNumber,
        IReadOnlyList<string> commitSubjects,
        IReadOnlyList<RevertedFile> revertedFiles,
        IReadOnlyList<SecretFinding> genericFindings,
        FalsePositiveConfirmation? confirmation = null,
        IReadOnlyList<Screenshot>? screenshots = null,
        ScreenshotRequirement? screenshotRequirement = null,
        IReadOnlyList<Screenshot.Attached>? shownImages = null,
        string? pullRequestUrl = null,
        IReadOnlyList<string>? descriptionItems = null)
    {
        ArgumentNullException.ThrowIfNull(issueTitle);
        ArgumentNullException.ThrowIfNull(commitSubjects);
        ArgumentNullException.ThrowIfNull(revertedFiles);
        ArgumentNullException.ThrowIfNull(genericFindings);

        string title = $"{TypeOf(kind)}: {summary?.Value ?? SummaryFromIssueTitle(issueTitle, issueNumber)}";
        string body = Compose(
                heading: null,
                description,
                commitSubjects,
                revertedFiles,
                genericFindings,
                confirmation,
                screenshots ?? [],
                screenshotRequirement ?? ScreenshotRequirement.None,
                shownImages ?? [.. (screenshots ?? []).OfType<Screenshot.Attached>()],
                pullRequestUrl,
                descriptionItems ?? [])
            + "\n\nCloses #" + issueNumber.ToString(CultureInfo.InvariantCulture);

        return new PullRequestText(title, body);
    }

    /// <summary>
    /// The body of the summary comment posted on an existing pull request after a later run: laid out as the pull request
    /// body, under a heading naming <paramref name="runKind"/> (an <c>IssueSummary</c> run kind; none when it is
    /// <see langword="null"/>). It carries no closing keyword, as the pull request body already links the issue.
    /// </summary>
    public static string SummaryComment(
        string? runKind,
        PullRequestDescription? description,
        IReadOnlyList<string> commitSubjects,
        IReadOnlyList<RevertedFile> revertedFiles,
        IReadOnlyList<SecretFinding> genericFindings,
        FalsePositiveConfirmation? confirmation = null,
        IReadOnlyList<Screenshot>? screenshots = null,
        ScreenshotRequirement? screenshotRequirement = null,
        string? pullRequestUrl = null,
        IReadOnlyList<string>? descriptionItems = null)
    {
        ArgumentNullException.ThrowIfNull(commitSubjects);
        ArgumentNullException.ThrowIfNull(revertedFiles);
        ArgumentNullException.ThrowIfNull(genericFindings);

        return Compose(
            HeadingOf(runKind),
            description,
            commitSubjects,
            revertedFiles,
            genericFindings,
            confirmation,
            screenshots ?? [],
            screenshotRequirement ?? ScreenshotRequirement.None,
            [.. (screenshots ?? []).OfType<Screenshot.Attached>()],
            pullRequestUrl,
            descriptionItems ?? []);
    }

    // One alert leads with everything a reviewer must check; the diff gate's lists sit collapsed below, as their alert
    // lines already carry the counts. Blank lines surround each <details> body because GitLab renders Markdown inside it
    // only then.
    private static string Compose(
        string? heading,
        PullRequestDescription? description,
        IReadOnlyList<string> commitSubjects,
        IReadOnlyList<RevertedFile> revertedFiles,
        IReadOnlyList<SecretFinding> genericFindings,
        FalsePositiveConfirmation? confirmation,
        IReadOnlyList<Screenshot> screenshots,
        ScreenshotRequirement screenshotRequirement,
        IReadOnlyList<Screenshot.Attached> shownImages,
        string? pullRequestUrl,
        IReadOnlyList<string> descriptionItems)
    {
        List<string> blocks = [];

        if (Alert(description, revertedFiles.Count, genericFindings.Count, screenshots, screenshotRequirement, descriptionItems) is { } alert)
        {
            blocks.Add(alert);
        }

        string? cause = description?.Cause is { } text ? "**Cause:** " + ModelMarkdown.Inline(text) : null;
        if (heading is not null || cause is not null)
        {
            blocks.Add(string.Join('\n', new[] { heading is null ? null : "### " + heading, cause }.OfType<string>()));
        }

        if (description is null)
        {
            blocks.Add(ChangesFromCommitSubjects(commitSubjects));
            AddScreenshots(blocks, shownImages);
        }
        else
        {
            blocks.Add(BulletList("**Changes**", description.Changes));
            blocks.Add(BulletList("**Verified**", description.Verification));
            AddRequiredByTheIssue(blocks, description, descriptionItems);
            AddScreenshots(blocks, shownImages);

            if (description.CriterionTests.Count > 0)
            {
                blocks.Add(Details(
                    $"Tests by criterion ({description.CriterionTests.Count.ToString(CultureInfo.InvariantCulture)})",
                    string.Join('\n', description.CriterionTests.Select(CriterionTestsItem))));
            }

            if (description.Notes is { } notes)
            {
                blocks.Add(Details(ImplementationNotesSummary, ModelMarkdown.Block(notes)));
            }
        }

        if (revertedFiles.Count > 0)
        {
            blocks.Add(Details(
                $"Reverted files ({revertedFiles.Count.ToString(CultureInfo.InvariantCulture)})",
                string.Join('\n', revertedFiles.Select(file => RevertedFileItem(file, pullRequestUrl)))));
        }

        if (genericFindings.Count > 0)
        {
            blocks.Add(Details(
                $"Possible secrets ({genericFindings.Count.ToString(CultureInfo.InvariantCulture)})",
                FindingItems(genericFindings)));
        }

        if (confirmation is not null)
        {
            blocks.Add(ConfirmedFindingsDetails(confirmation));
        }

        return string.Join("\n\n", blocks);
    }

    // Confirmed false positives get no alert line: a person already decided them, so they are a record.
    private static string? Alert(
        PullRequestDescription? description,
        int revertedFileCount,
        int genericFindingCount,
        IReadOnlyList<Screenshot> screenshots,
        ScreenshotRequirement screenshotRequirement,
        IReadOnlyList<string> descriptionItems)
    {
        List<string> lines = [];

        if (revertedFileCount > 0)
        {
            lines.Add(revertedFileCount == 1
                ? "1 file was reverted by Foundry's diff gate and is missing from this change."
                : $"{revertedFileCount.ToString(CultureInfo.InvariantCulture)} files were reverted by Foundry's diff gate and are missing from this change.");
        }

        if (genericFindingCount > 0)
        {
            lines.Add(genericFindingCount == 1
                ? "1 line matched a generic secret pattern; check it is not a real secret."
                : $"{genericFindingCount.ToString(CultureInfo.InvariantCulture)} lines matched a generic secret pattern; check none is a real secret.");
        }

        lines.AddRange(screenshots.OfType<Screenshot.NotAttached>().Select(NotAttachedLine));

        // A listed image that failed to upload already has its own line, so only a set the verdict never listed warns here.
        if (screenshotRequirement == ScreenshotRequirement.Required && screenshots.Count == 0)
        {
            lines.Add(description?.ScreenshotsSkipped is { } reason
                ? ScreenshotsSkippedPrefix + ModelMarkdown.Inline(reason)
                : MissingScreenshotsLine);
        }

        lines.AddRange(ListedItems(descriptionItems)
            .Where(item => AnswerTo(description, item.Id) is null)
            .Select(item => NotRecordedPrefix + ModelMarkdown.Inline(item.Text)));

        lines.AddRange((description?.Attention ?? []).Select(ModelMarkdown.Inline));

        // GitHub recognises the alert tag only on a line of its own.
        return lines.Count == 0 ? null : "> [!WARNING]\n" + string.Join('\n', lines.Select(line => "> - " + line));
    }

    // Only the ids the run was dispatched with count: an answer to any other id has no item to sit under.
    private static void AddRequiredByTheIssue(List<string> blocks, PullRequestDescription description, IReadOnlyList<string> descriptionItems)
    {
        string[] entries = [.. ListedItems(descriptionItems)
            .Select(item => (item.Text, Answer: AnswerTo(description, item.Id)))
            .Where(entry => entry.Answer is not null)
            .Select(entry => $"**{ModelMarkdown.Inline(entry.Text)}**\n\n{ModelMarkdown.Block(entry.Answer!)}")];

        if (entries.Length > 0)
        {
            blocks.Add(RequiredByTheIssueLabel + "\n\n" + string.Join("\n\n", entries));
        }
    }

    private static IEnumerable<(DescriptionItemId Id, string Text)> ListedItems(IReadOnlyList<string> descriptionItems) =>
        descriptionItems
            .Select((text, index) => (Id: DescriptionItemId.For(index + 1), Text: text))
            .Where(item => item.Id is not null)
            .Select(item => (item.Id!.Value, item.Text));

    private static string? AnswerTo(PullRequestDescription? description, DescriptionItemId id) =>
        description?.DescriptionItems.FirstOrDefault(answer => answer.Id == id)?.Text;

    // Every screenshot the run attached stays visible, whatever triage asked for: the images exist for the person reviewing.
    // The caption is model text, so it goes through Inline and sits in its own paragraph, where nothing it leaves open can
    // reach the image; the alt text is the allowlisted file name.
    private static void AddScreenshots(List<string> blocks, IReadOnlyList<Screenshot.Attached> attached)
    {
        if (attached.Count == 0)
        {
            return;
        }

        blocks.Add("**Screenshots**\n\n" + string.Join(
            "\n\n",
            attached.Select(shot => $"{ModelMarkdown.Inline(shot.Caption.Value)}\n\n![{shot.File.Value}]({shot.Url.Value})")));
    }

    private static string NotAttachedLine(Screenshot.NotAttached shot) =>
        $"Screenshot {ModelMarkdown.CodeSpan(shot.File.Value)} was not attached: {ErrorOf(shot.Error)}";

    private static string ErrorOf(ScreenshotUploadError error) => error switch
    {
        ScreenshotUploadError.Invalid => "invalid",
        ScreenshotUploadError.TooLarge => "too_large",
        ScreenshotUploadError.UnsupportedHost => "unsupported_host",
        ScreenshotUploadError.Forbidden => "forbidden",
        ScreenshotUploadError.Failed => "failed",
        _ => throw new UnreachableException($"Unhandled {nameof(ScreenshotUploadError)}: {error}"),
    };

    private static string? HeadingOf(string? runKind) => runKind switch
    {
        IssueSummary.ChecksFixRunKind => "Checks fix",
        IssueSummary.ReviewFixRunKind => "Review fix",
        IssueSummary.FindingsFixRunKind => "Review findings fix",
        IssueSummary.ConflictFixRunKind => "Conflict fix",
        IssueSummary.InputResumeRunKind => "Resumed with input",
        IssueSummary.ContinuationRunKind => "Continuation",
        IssueSummary.FreshRunKind => "Update",
        _ => null,
    };

    private static string BulletList(string label, IEnumerable<string> items) =>
        label + "\n" + string.Join('\n', items.Select(item => "- " + ModelMarkdown.Inline(item)));

    // File, name and reason are model text: the first two go through CodeSpan, the reason through Inline.
    private static string CriterionTestsItem(CriterionTestAnswer answer) =>
        answer.Tests.Count > 0
            ? $"- {answer.Id}: " + string.Join("; ", answer.Tests.Select(test => $"{ModelMarkdown.CodeSpan(test.Name)} in {ModelMarkdown.CodeSpan(test.File)}"))
            : $"- {answer.Id}: no test — {ModelMarkdown.Inline(answer.NoTest!)}";

    private static string Details(string summary, string body) =>
        $"<details><summary>{summary}</summary>\n\n{body}\n\n</details>";

    private static string TypeOf(PullRequestKind kind) => kind switch
    {
        PullRequestKind.Feature => "feat",
        PullRequestKind.Bug => "fix",
        PullRequestKind.Refactor => "refactor",
        PullRequestKind.Documentation => "docs",
        PullRequestKind.Unclassified => "feat",
        _ => throw new UnreachableException($"Unhandled {nameof(PullRequestKind)}: {kind}"),
    };

    // The issue title stands in for a missing summary, so it is held to the same one-line length limit.
    private static string SummaryFromIssueTitle(string issueTitle, int issueNumber)
    {
        string collapsed = Whitespace().Replace(issueTitle, " ").Trim();

        if (collapsed.Length == 0)
        {
            return $"resolve issue #{issueNumber.ToString(CultureInfo.InvariantCulture)}";
        }

        if (PullRequestSummary.TryCreate(collapsed) is { } fits)
        {
            return fits.Value;
        }

        string cut = TruncateToRunes(collapsed, PullRequestSummary.MaxLength - Ellipsis.Length);
        int lastSpace = cut.LastIndexOf(' ');

        // Cut at the last whole word unless that throws away most of the room.
        if (lastSpace > cut.Length / 2)
        {
            cut = cut[..lastSpace];
        }

        return cut.TrimEnd() + Ellipsis;
    }

    private static string TruncateToRunes(string value, int maxRunes)
    {
        int length = 0;
        int runes = 0;

        foreach (Rune rune in value.EnumerateRunes())
        {
            if (runes == maxRunes)
            {
                break;
            }

            length += rune.Utf16SequenceLength;
            runes++;
        }

        return value[..length];
    }

    private static string ChangesFromCommitSubjects(IReadOnlyList<string> commitSubjects)
    {
        string[] subjects = [.. commitSubjects
            .Select(subject => subject.Trim())
            .Where(subject => subject.Length > 0)];

        return subjects.Length == 0 ? NoChangesListedSentence : BulletList("**Changes**", subjects);
    }

    // The pull request opened by a run has no URL yet, so its body names the bytes by sha256 alone; the link to the file
    // at the run commit follows once the URL exists.
    private static string RevertedFileItem(RevertedFile file, string? pullRequestUrl)
    {
        string item = $"- {ModelMarkdown.CodeSpan(file.Path)}: {ReasonOf(file.Reason)} ({FileSize(file.SizeBytes)})";
        if (file.Identity is not { } identity)
        {
            return item;
        }

        item += $", sha256 {ModelMarkdown.CodeSpan(identity.Sha256)}";
        return ProviderUrls.FileUrl(pullRequestUrl, identity.Commit, file.Path) is { } url
            ? $"{item}, [view file]({url})"
            : item;
    }

    // The pull request is the lasting record that a person, not the scanner, let these findings through. It names where
    // and which rule only, because a finding never holds a matched value.
    private static string ConfirmedFindingsDetails(FalsePositiveConfirmation confirmation)
    {
        string confirmedAt = confirmation.ConfirmedAt.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

        return Details(
            $"Confirmed false positives ({confirmation.Findings.Count.ToString(CultureInfo.InvariantCulture)})",
            $"An operator confirmed these possible secrets as false positives on {confirmedAt} UTC, so Foundry published them.\n\n"
                + FindingItems(confirmation.Findings));
    }

    private static string FindingItems(IReadOnlyList<SecretFinding> findings) =>
        string.Join('\n', findings.Select(finding =>
            $"- {ModelMarkdown.CodeSpan(finding.Path)} line {finding.Line.ToString(CultureInfo.InvariantCulture)}: rule {ModelMarkdown.CodeSpan(finding.RuleId)}"));

    private static string ReasonOf(RevertedFileReason reason) => reason switch
    {
        RevertedFileReason.Oversized => "too large",
        RevertedFileReason.Binary => "binary",
        _ => throw new UnreachableException($"Unhandled {nameof(RevertedFileReason)}: {reason}"),
    };

    // Base 1024, one decimal, a trailing ".0" dropped: 940 B, 12.4 KB, 3.1 MB.
    private static string FileSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        string number = unit == 0
            ? bytes.ToString(CultureInfo.InvariantCulture)
            : Math.Round(value, 1, MidpointRounding.AwayFromZero).ToString("0.#", CultureInfo.InvariantCulture);
        return number + " " + units[unit];
    }

    [GeneratedRegex(@"\s+", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Whitespace();
}
