using System.Globalization;

using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Providers.Comments;
using Foundry.Modules.Monitoring.Features.Providers.Feedback;
using Foundry.Shared;

namespace Foundry.Modules.Monitoring.Infrastructure.GitLab;

/// <summary>Looks authors up by user ID, which GitLab's member endpoint takes; a deleted account has none.</summary>
internal sealed class GitLabWriteAccessReader(
    GitLabHttpClient httpClient,
    string token,
    Uri apiBaseUrl,
    RepositorySlug slug) : IWriteAccessReader
{
    public Uri ApiBaseUrl => apiBaseUrl;

    public RepositorySlug Slug => slug;

    public string? AuthorKey(ProviderComment comment) =>
        comment.AuthorId?.ToString(CultureInfo.InvariantCulture);

    public Task<Result<RepositoryVisibility>> ReadVisibilityAsync(CancellationToken cancellationToken) =>
        httpClient.GetProjectVisibilityAsync(apiBaseUrl, slug, token, cancellationToken);

    public Task<Result<bool>> HasWriteAccessAsync(string authorKey, CancellationToken cancellationToken) =>
        httpClient.HasWriteAccessAsync(
            apiBaseUrl, slug, long.Parse(authorKey, CultureInfo.InvariantCulture), token, cancellationToken);
}
