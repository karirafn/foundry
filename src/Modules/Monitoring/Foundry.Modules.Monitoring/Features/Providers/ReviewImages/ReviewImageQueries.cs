using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Features.CredentialResolution;
using Foundry.Shared;

using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Monitoring.Features.Providers.ReviewImages;

internal sealed class ReviewImageQueries(
    DbContext dbContext,
    IIssueProviderFactory providerFactory,
    ICredentialResolver credentialResolver,
    ReviewImageDownloader downloader) : IReviewImageQueries
{
    public async Task<Result<IReadOnlyList<ReviewImageDownload>>> DownloadReviewImagesAsync(
        MonitoredRepositoryId repositoryId,
        IReadOnlyList<string> links,
        CancellationToken cancellationToken)
    {
        if (links.Count == 0)
        {
            return Result<IReadOnlyList<ReviewImageDownload>>.Ok([]);
        }

        Result<(IIssueProvider Provider, MonitoredRepository Repo)> resolved = await RepositoryProviderResolution.ResolveAsync(
            dbContext, credentialResolver, providerFactory, repositoryId, cancellationToken);

        if (resolved is not Result<(IIssueProvider, MonitoredRepository)>.Success resolvedSuccess)
        {
            Error error = ((Result<(IIssueProvider, MonitoredRepository)>.Failure)resolved).Error;
            return Result<IReadOnlyList<ReviewImageDownload>>.Fail(error);
        }

        (IIssueProvider provider, MonitoredRepository repo) = resolvedSuccess.Value;
        List<ReviewImageDownload> downloads = [];
        int attempted = 0;

        foreach (string link in links)
        {
            if (provider.ResolveReviewImage(repo.Slug, link) is not { } request)
            {
                downloads.Add(new ReviewImageDownload.NotAnUpload(link));
            }
            else if (attempted >= IReviewImageQueries.MaxDownloads)
            {
                downloads.Add(new ReviewImageDownload.Failed(
                    link,
                    $"more than {IReviewImageQueries.MaxDownloads} images in the run"));
            }
            else
            {
                attempted++;
                downloads.Add(await downloader.DownloadAsync(link, request, cancellationToken));
            }
        }

        return Result<IReadOnlyList<ReviewImageDownload>>.Ok(downloads);
    }
}
