using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Providers.Comments;
using Foundry.Modules.Monitoring.Features.Providers.Feedback;
using Foundry.Shared;

namespace Foundry.Modules.Monitoring.Infrastructure.GitHub;

/// <summary>Looks authors up by login; the comment readers map a deleted account to an empty login.</summary>
internal sealed class GitHubWriteAccessReader(
    GitHubHttpClient httpClient,
    string token,
    Uri apiBaseUrl,
    RepositorySlug slug) : IWriteAccessReader
{
    public Uri ApiBaseUrl => apiBaseUrl;

    public RepositorySlug Slug => slug;

    public string? AuthorKey(ProviderComment comment) =>
        string.IsNullOrEmpty(comment.AuthorLogin) ? null : comment.AuthorLogin;

    public Task<Result<RepositoryVisibility>> ReadVisibilityAsync(CancellationToken cancellationToken) =>
        httpClient.GetRepositoryVisibilityAsync(apiBaseUrl, slug, token, cancellationToken);

    public Task<Result<bool>> HasWriteAccessAsync(string authorKey, CancellationToken cancellationToken) =>
        httpClient.HasWriteAccessAsync(apiBaseUrl, slug, authorKey, token, cancellationToken);
}
