using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Shared;

namespace Foundry.Testing;

/// <summary>
/// <see cref="IIssueImageQueries"/> stub that answers each link with its configured download, or
/// <see cref="IssueImageDownload.NotAnUpload"/>, and records the links it was asked for.
/// </summary>
public sealed class StubIssueImageQueries : IIssueImageQueries
{
    private readonly Dictionary<string, IssueImageDownload> _byLink = new(StringComparer.Ordinal);
    private readonly List<IReadOnlyList<string>> _requests = [];
    private Error? _failure;

    public IReadOnlyList<IReadOnlyList<string>> Requests => _requests;

    public StubIssueImageQueries WithImage(string link, IssueImageFormat format, byte[] content)
    {
        _byLink[link] = new IssueImageDownload.Downloaded(link, format, content);
        return this;
    }

    public StubIssueImageQueries WithFailedImage(string link, string reason)
    {
        _byLink[link] = new IssueImageDownload.Failed(link, reason);
        return this;
    }

    public StubIssueImageQueries WithFailure(Error error)
    {
        _failure = error;
        return this;
    }

    public Task<Result<IReadOnlyList<IssueImageDownload>>> DownloadIssueImagesAsync(
        MonitoredRepositoryId repositoryId,
        IReadOnlyList<string> links,
        CancellationToken cancellationToken)
    {
        _requests.Add(links);
        return Task.FromResult(_failure is { } failure
            ? Result<IReadOnlyList<IssueImageDownload>>.Fail(failure)
            : Result<IReadOnlyList<IssueImageDownload>>.Ok(
                [.. links.Select(link => _byLink.GetValueOrDefault(link) ?? new IssueImageDownload.NotAnUpload(link))]));
    }
}
