using Foundry.Shared;

namespace Foundry.Modules.Monitoring.Contracts.Queries;

/// <summary>Downloads the images review comments link to, on the host, with the repository's account token.</summary>
public interface IReviewImageQueries
{
    /// <summary>
    /// Answers one <see cref="ReviewImageDownload"/> per link in <paramref name="links"/>, in order. Only uploads on the
    /// repository's own provider are fetched, at most <see cref="MaxDownloads"/> of them; a later upload answers
    /// <see cref="ReviewImageDownload.Failed"/>. A failure is never a reason to block a run: callers name it in the prompt.
    /// </summary>
    Task<Result<IReadOnlyList<ReviewImageDownload>>> DownloadReviewImagesAsync(
        MonitoredRepositoryId repositoryId,
        IReadOnlyList<string> links,
        CancellationToken cancellationToken);

    const int MaxDownloads = 10;
}
