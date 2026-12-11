namespace Foundry.Modules.Monitoring.Contracts;

/// <summary>The image formats a review image is accepted in; any other content type is not fetched.</summary>
public enum ReviewImageFormat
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
public abstract record ReviewImageDownload(string Link)
{
    public sealed record Downloaded(string Link, ReviewImageFormat Format, ReadOnlyMemory<byte> Content)
        : ReviewImageDownload(Link);

    /// <summary>The link is not an upload on the repository's provider, so it was not fetched with the credential.</summary>
    public sealed record NotAnUpload(string Link) : ReviewImageDownload(Link);

    public sealed record Failed(string Link, string Reason) : ReviewImageDownload(Link);
}
