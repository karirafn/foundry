using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

using Foundry.Modules.Monitoring.Contracts;
using Foundry.Shared.Infrastructure.Docker;

namespace Foundry.Modules.Workers.Features.ContainerSpec;

/// <summary>
/// The images the issue texts a run reads link to (its body, thread comments, clarification inputs, review comments and
/// Referenced Issue bodies), keyed by link: the local file each one was written to, or why it
/// was not fetched. Fetched per dispatch and never persisted; a review run downloads them again.
/// </summary>
internal sealed partial class IssueImages
{
    /// <summary>Where a revision run finds its images: inside the Hand-off volume, never in the checkout it could commit.</summary>
    public const string RevisionDirectory = "/handoff/in/images";

    /// <summary>Where a review run finds its images: inside <c>/handoff/in/review</c>, the one directory it may read (ADR 0114).</summary>
    public const string ReviewDirectory = "/handoff/in/review/images";

    // The worker image's node user (node:24-bookworm-slim), which the entrypoint drops to before claude starts.
    private const int WorkerUid = 1000;
    private const int DirectoryMode = 0b111_101_101;
    private const int FileMode = 0b110_100_100;

    private readonly Dictionary<string, IssueImage> _byLink;

    private IssueImages(Dictionary<string, IssueImage> byLink, IReadOnlyList<ContainerFile> files)
    {
        _byLink = byLink;
        Files = files;
    }

    public static IssueImages None { get; } = new(new Dictionary<string, IssueImage>(StringComparer.Ordinal), []);

    /// <summary>The directory and image files to upload into the run's container; empty when nothing was fetched.</summary>
    public IReadOnlyList<ContainerFile> Files { get; }

    /// <summary>
    /// The image links in <paramref name="comments"/>, each once, in the order they appear: markdown images and HTML
    /// <c>img</c> elements.
    /// </summary>
    public static IReadOnlyList<string> LinksIn(IEnumerable<ReviewComment> comments) =>
        LinksIn(comments.Select(comment => comment.Body));

    /// <summary>
    /// The image links in <paramref name="texts"/>, each once, in the order they appear: markdown images and HTML
    /// <c>img</c> elements.
    /// </summary>
    public static IReadOnlyList<string> LinksIn(IEnumerable<string> texts) =>
        [.. texts.SelectMany(LinksIn).Distinct(StringComparer.Ordinal)];

    /// <summary>
    /// The images as <paramref name="downloads"/> answered them. Image <c>n</c>, the 1-based position of its link among
    /// the downloads, is written to <c>&lt;directory&gt;/n.&lt;ext&gt;</c>.
    /// </summary>
    public static IssueImages From(IReadOnlyList<IssueImageDownload> downloads, string directory)
    {
        Dictionary<string, IssueImage> byLink = new(StringComparer.Ordinal);
        List<ContainerFile> files = [];

        for (int i = 0; i < downloads.Count; i++)
        {
            IssueImageDownload download = downloads[i];
            if (byLink.ContainsKey(download.Link))
            {
                continue;
            }

            switch (download)
            {
                case IssueImageDownload.Downloaded downloaded:
                    string path = string.Create(
                        CultureInfo.InvariantCulture,
                        $"{directory}/{i + 1}.{Extension(downloaded.Format)}");
                    files.Add(new ContainerFile.Bytes(path, downloaded.Content, WorkerUid, WorkerUid, FileMode));
                    byLink[download.Link] = new IssueImage.Fetched(download.Link, path);
                    break;
                case IssueImageDownload.NotAnUpload:
                    byLink[download.Link] = new IssueImage.NotFetched(
                        download.Link,
                        "not an upload on this repository's provider");
                    break;
                case IssueImageDownload.Failed failed:
                    byLink[download.Link] = new IssueImage.CouldNotBeFetched(download.Link, failed.Reason);
                    break;
                default:
                    throw new UnreachableException($"Unhandled IssueImageDownload variant: {download.GetType().Name}");
            }
        }

        if (files.Count > 0)
        {
            files.Insert(0, new ContainerFile.Directory(directory, WorkerUid, WorkerUid, DirectoryMode));
        }

        return new IssueImages(byLink, files);
    }

    /// <summary>Every link in <paramref name="links"/> as not fetched for <paramref name="reason"/>.</summary>
    public static IssueImages Unfetched(IReadOnlyList<string> links, string reason) =>
        new(
            links.Distinct(StringComparer.Ordinal).ToDictionary(
                link => link,
                IssueImage (link) => new IssueImage.CouldNotBeFetched(link, reason),
                StringComparer.Ordinal),
            []);

    /// <summary>
    /// One line per image link in <paramref name="body"/> this set knows, in order, each starting with a newline; empty
    /// when it knows none. The lines are raw text: the caller encodes them as it encodes the body.
    /// </summary>
    public string LinesFor(string body)
    {
        if (_byLink.Count == 0)
        {
            return string.Empty;
        }

        return string.Concat(LinksIn(body)
            .Distinct(StringComparer.Ordinal)
            .Where(_byLink.ContainsKey)
            .Select(link => "\n" + _byLink[link].Line));
    }

    private static IEnumerable<string> LinksIn(string markdown)
    {
        foreach (Match match in ImageLink().Matches(markdown))
        {
            yield return (match.Groups["markdown"].Success ? match.Groups["markdown"] : match.Groups["html"]).Value;
        }
    }

    private static string Extension(IssueImageFormat format) => format switch
    {
        IssueImageFormat.Png => "png",
        IssueImageFormat.Jpeg => "jpg",
        IssueImageFormat.Gif => "gif",
        IssueImageFormat.Webp => "webp",
        _ => throw new UnreachableException($"Unhandled IssueImageFormat: {format}"),
    };

    // A markdown image ![alt](link "title") or ![alt](<link>), or an HTML img element's src attribute.
    [GeneratedRegex(
        """!\[[^\]]*\]\(\s*<?(?<markdown>[^\s()<>]+)>?(?:\s+(?:"[^"]*"|'[^']*'))?\s*\)|<img\b[^>]*?\ssrc\s*=\s*["'](?<html>[^"']+)["']""",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex ImageLink();

    private abstract record IssueImage(string Link)
    {
        public abstract string Line { get; }

        public sealed record Fetched(string Link, string Path) : IssueImage(Link)
        {
            public override string Line => $"Image: {Path} (from {Link})";
        }

        public sealed record CouldNotBeFetched(string Link, string Reason) : IssueImage(Link)
        {
            public override string Line => $"Image {Link} could not be fetched: {Reason}";
        }

        public sealed record NotFetched(string Link, string Reason) : IssueImage(Link)
        {
            public override string Line => $"Image {Link} not fetched: {Reason}";
        }
    }
}
