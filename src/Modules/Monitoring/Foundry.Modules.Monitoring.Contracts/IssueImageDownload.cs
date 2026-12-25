namespace Foundry.Modules.Monitoring.Contracts;

/// <summary>The image formats a review image is accepted in; any other content type is not fetched.</summary>
public enum IssueImageFormat
{
    Png,
    Jpeg,
    Gif,
    Webp,
}

/// <summary>
/// What became of one image link in a review comment: its bytes, or why there are none. <see cref="Link"/> is the link
/// as the comment wrote it.
/// </summary>
public abstract record IssueImageDownload(string Link)
{
    public sealed record Downloaded(string Link, IssueImageFormat Format, ReadOnlyMemory<byte> Content)
        : IssueImageDownload(Link);

    /// <summary>The link is not an upload on the repository's provider, so it was not fetched with the credential.</summary>
    public sealed record NotAnUpload(string Link) : IssueImageDownload(Link);

    public sealed record Failed(string Link, string Reason) : IssueImageDownload(Link);
}
