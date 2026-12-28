using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Providers.Feedback;
using Foundry.Shared;

namespace Foundry.Modules.Monitoring.Features.Providers.Comments;

/// <summary>One provider's reads of a repository's visibility and of a comment author's write access.</summary>
internal interface IWriteAccessReader
{
    Uri ApiBaseUrl { get; }

    RepositorySlug Slug { get; }

    /// <summary>
    /// The key the provider looks a comment's author up by; <see langword="null"/> when the comment has no author
    /// (a deleted account).
    /// </summary>
    string? AuthorKey(ProviderComment comment);

    Task<Result<RepositoryVisibility>> ReadVisibilityAsync(CancellationToken cancellationToken);

    /// <summary>Whether the author can write to the repository; a provider's "not found" answer is <see langword="false"/>.</summary>
    Task<Result<bool>> HasWriteAccessAsync(string authorKey, CancellationToken cancellationToken);
}
