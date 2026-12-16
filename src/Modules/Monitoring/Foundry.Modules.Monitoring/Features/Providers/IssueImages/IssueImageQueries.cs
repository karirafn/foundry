using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Features.CredentialResolution;
using Foundry.Shared;

using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Monitoring.Features.Providers.IssueImages;

internal sealed class IssueImageQueries(
    DbContext dbContext,
    IIssueProviderFactory providerFactory,
    ICredentialResolver credentialResolver,
    IssueImageDownloader downloader) : IIssueImageQueries
{
    public async Task<Result<IReadOnlyList<IssueImageDownload>>> DownloadIssueImagesAsync(
        MonitoredRepositoryId repositoryId,
        IReadOnlyList<string> links,
        CancellationToken cancellationToken)
    {
        if (links.Count == 0)
        {
            return Result<IReadOnlyList<IssueImageDownload>>.Ok([]);
        }

        Result<(IIssueProvider Provider, MonitoredRepository Repo)> resolved = await RepositoryProviderResolution.ResolveAsync(
            dbContext, credentialResolver, providerFactory, repositoryId, cancellationToken);

        if (resolved is not Result<(IIssueProvider, MonitoredRepository)>.Success resolvedSuccess)
        {
            Error error = ((Result<(IIssueProvider, MonitoredRepository)>.Failure)resolved).Error;
            return Result<IReadOnlyList<IssueImageDownload>>.Fail(error);
        }

        (IIssueProvider provider, MonitoredRepository repo) = resolvedSuccess.Value;
        List<IssueImageDownload> downloads = [];
        int attempted = 0;

        foreach (string link in links)
        {
            if (provider.ResolveIssueImage(repo.Slug, link) is not { } request)
            {
                downloads.Add(new IssueImageDownload.NotAnUpload(link));
            }
            else if (attempted >= IIssueImageQueries.MaxDownloads)
            {
                downloads.Add(new IssueImageDownload.Failed(
                    link,
                    $"more than {IIssueImageQueries.MaxDownloads} images in the run"));
            }
            else
            {
                attempted++;
                downloads.Add(await downloader.DownloadAsync(link, request, cancellationToken));
            }
        }

        return Result<IReadOnlyList<IssueImageDownload>>.Ok(downloads);
    }
}
