using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Shared;

namespace Foundry.Testing;

/// <summary>
/// <see cref="IReviewImageQueries"/> stub that answers each link with its configured download, or
/// <see cref="ReviewImageDownload.NotAnUpload"/>, and records the links it was asked for.
/// </summary>
public sealed class StubReviewImageQueries : IReviewImageQueries
{
    private readonly Dictionary<string, ReviewImageDownload> _byLink = new(StringComparer.Ordinal);
    private readonly List<IReadOnlyList<string>> _requests = [];
    private Error? _failure;

    public IReadOnlyList<IReadOnlyList<string>> Requests => _requests;

    public StubReviewImageQueries WithImage(string link, ReviewImageFormat format, byte[] content)
    {
        _byLink[link] = new ReviewImageDownload.Downloaded(link, format, content);
        return this;
    }

    public StubReviewImageQueries WithFailedImage(string link, string reason)
    {
        _byLink[link] = new ReviewImageDownload.Failed(link, reason);
        return this;
    }

    public StubReviewImageQueries WithFailure(Error error)
    {
        _failure = error;
        return this;
    }

    public Task<Result<IReadOnlyList<ReviewImageDownload>>> DownloadReviewImagesAsync(
        MonitoredRepositoryId repositoryId,
        IReadOnlyList<string> links,
        CancellationToken cancellationToken)
    {
        _requests.Add(links);
        return Task.FromResult(_failure is { } failure
            ? Result<IReadOnlyList<ReviewImageDownload>>.Fail(failure)
            : Result<IReadOnlyList<ReviewImageDownload>>.Ok(
                [.. links.Select(link => _byLink.GetValueOrDefault(link) ?? new ReviewImageDownload.NotAnUpload(link))]));
    }
}
