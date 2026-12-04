using System.Text.RegularExpressions;

namespace Foundry.Modules.Workers.Domain.ValueObjects;

/// <summary>
/// The name of a screenshot a run wrote under <c>out/screenshots/</c> on its Hand-off volume (ADR 0136). The allowlist
/// keeps the name inert wherever it goes: a path segment, a URL query value, an environment line, Markdown alt text.
/// </summary>
public sealed partial record ScreenshotFile
{
    private ScreenshotFile(string value)
    {
        Value = value;
    }

    public string Value { get; }

    /// <summary>Returns the name, or <see langword="null"/> when <paramref name="value"/> is off the allowlist.</summary>
    public static ScreenshotFile? TryCreate(string? value) =>
        value is not null && Pattern().IsMatch(value) ? new ScreenshotFile(value) : null;

    public override string ToString() => Value;

    // Matches workers/roles/implement/verdict.schema.json and publisher.sh's SCREENSHOT_NAME_PATTERN.
    [GeneratedRegex(@"\A[a-z0-9][a-z0-9-]{0,62}\.png\z", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Pattern();
}

/// <summary>The one-line caption a run gives a screenshot: 1 to <see cref="MaxLength"/> characters, one line.</summary>
public sealed record ScreenshotCaption
{
    /// <summary>Counted in Unicode code points, as the verdict schema's <c>maxLength</c> is.</summary>
    public const int MaxLength = 120;

    private ScreenshotCaption(string value)
    {
        Value = value;
    }

    public string Value { get; }

    /// <summary>Returns the caption, or <see langword="null"/> when <paramref name="value"/> is blank, spans lines or is too long.</summary>
    public static ScreenshotCaption? TryCreate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.AsSpan().IndexOfAny('\r', '\n') >= 0
            || value.EnumerateRunes().Count() > MaxLength)
        {
            return null;
        }

        return new ScreenshotCaption(value);
    }

    public override string ToString() => Value;
}

/// <summary>
/// Where the provider serves an uploaded screenshot: an absolute https URL (GitHub's user attachments), or a
/// project-relative <c>/uploads/</c> path (GitLab), which renders in that project's merge request description.
/// </summary>
public sealed partial record ScreenshotUrl
{
    private ScreenshotUrl(string value)
    {
        Value = value;
    }

    public string Value { get; }

    /// <summary>
    /// Returns the URL, or <see langword="null"/> for any other value. Characters that could end a Markdown link
    /// destination or start markup are refused, so the URL is inert inside <c>![…](…)</c>.
    /// </summary>
    public static ScreenshotUrl? TryCreate(string? value) =>
        value is not null && Pattern().IsMatch(value) ? new ScreenshotUrl(value) : null;

    public override string ToString() => Value;

    [GeneratedRegex(
        @"\A(?:https://[A-Za-z0-9.-]+(?::[0-9]{1,5})?/|/uploads/)[A-Za-z0-9._~/%+=&?#:@!$,;*-]*\z",
        RegexOptions.None,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex Pattern();
}

/// <summary>A screenshot a run's verdict lists in <c>pullRequest.screenshots</c>, with the caption the run gave it.</summary>
public sealed record ListedScreenshot(ScreenshotFile File, ScreenshotCaption Caption)
{
    /// <summary>The most screenshots a verdict lists, as the verdict schema's <c>maxItems</c> holds.</summary>
    public const int MaxCount = 20;

    /// <summary>Returns the entry, or <see langword="null"/> when its name or caption breaks the rules.</summary>
    public static ListedScreenshot? TryCreate(string? file, string? caption) =>
        ScreenshotFile.TryCreate(file) is { } name && ScreenshotCaption.TryCreate(caption) is { } text
            ? new ListedScreenshot(name, text)
            : null;

    /// <summary>The entries that keep the rules, the first of each repeated name, in the order given.</summary>
    public static IReadOnlyList<ListedScreenshot> Valid(IEnumerable<(string? File, string? Caption)> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        List<ListedScreenshot> listed = [];
        foreach ((string? file, string? caption) in entries)
        {
            if (TryCreate(file, caption) is { } entry && listed.TrueForAll(existing => existing.File != entry.File))
            {
                listed.Add(entry);
            }
        }

        return listed;
    }
}

/// <summary>Why the Publisher did not upload a listed screenshot, as its <c>FOUNDRY_SCREENSHOT … error=</c> kind names it.</summary>
public enum ScreenshotUploadError
{
    /// <summary>Not a regular PNG file under an allowlisted name.</summary>
    Invalid,

    /// <summary>Larger than the Publisher's 10 MiB cap.</summary>
    TooLarge,

    /// <summary>The provider host has no upload endpoint Foundry uses (GitHub Enterprise Server).</summary>
    UnsupportedHost,

    /// <summary>The provider refused the upload (HTTP 403 or 404).</summary>
    Forbidden,

    /// <summary>Any other failure, including a response with no usable URL.</summary>
    Failed,
}

/// <summary>What the Publisher reported for one screenshot it was asked to upload.</summary>
public abstract record ScreenshotUpload(ScreenshotFile File)
{
    public sealed record Uploaded(ScreenshotFile File, ScreenshotUrl Url) : ScreenshotUpload(File);

    public sealed record NotUploaded(ScreenshotFile File, ScreenshotUploadError Error) : ScreenshotUpload(File);
}

/// <summary>
/// One entry of a run's Screenshot Set (ADR 0136): a listed screenshot joined to its upload, attached to the pull request
/// under its URL, or not attached for the reason the Publisher gave.
/// </summary>
public abstract record Screenshot(ScreenshotFile File, ScreenshotCaption Caption)
{
    public sealed record Attached(ScreenshotFile File, ScreenshotCaption Caption, ScreenshotUrl Url)
        : Screenshot(File, Caption);

    public sealed record NotAttached(ScreenshotFile File, ScreenshotCaption Caption, ScreenshotUploadError Error)
        : Screenshot(File, Caption);

    /// <summary>
    /// The Screenshot Set: one entry per listed screenshot, in the verdict's order, joined to its upload by file name. A
    /// listed screenshot the Publisher reported nothing for is <see cref="ScreenshotUploadError.Failed"/>; an upload for a
    /// name the verdict does not list is dropped.
    /// </summary>
    public static IReadOnlyList<Screenshot> Join(IReadOnlyList<ListedScreenshot> listed, IReadOnlyList<ScreenshotUpload> uploads)
    {
        ArgumentNullException.ThrowIfNull(listed);
        ArgumentNullException.ThrowIfNull(uploads);

        return [.. listed.Select(entry => (Screenshot)(uploads.FirstOrDefault(upload => upload.File == entry.File) switch
        {
            ScreenshotUpload.Uploaded uploaded => new Attached(entry.File, entry.Caption, uploaded.Url),
            ScreenshotUpload.NotUploaded notUploaded => new NotAttached(entry.File, entry.Caption, notUploaded.Error),
            _ => new NotAttached(entry.File, entry.Caption, ScreenshotUploadError.Failed),
        }))];
    }
}
