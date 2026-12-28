using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Providers.Comments;
using Foundry.Shared;

using Microsoft.Extensions.Caching.Memory;

namespace Foundry.Modules.Monitoring.Infrastructure;

/// <summary>
/// Caches a repository's visibility and its authors' write access, keyed by (apiBaseUrl.Host, slug.FullPath, author)
/// so an answer for one repository is never used for another. A "no write access" answer is kept briefly, so access
/// granted after commenting counts soon; a failed lookup is never cached.
/// </summary>
internal sealed class WriteAccessCache(IMemoryCache memoryCache)
{
    internal static readonly TimeSpan VisibilityLifetime = TimeSpan.FromMinutes(10);
    internal static readonly TimeSpan WriteAccessLifetime = TimeSpan.FromMinutes(10);
    internal static readonly TimeSpan NoWriteAccessLifetime = TimeSpan.FromMinutes(1);

    public async Task<Result<RepositoryVisibility>> GetOrReadVisibilityAsync(
        Uri apiBaseUrl,
        RepositorySlug slug,
        Func<Task<Result<RepositoryVisibility>>> read)
    {
        string cacheKey = $"repository-visibility:{apiBaseUrl.Host}:{slug.FullPath}";

        if (memoryCache.TryGetValue(cacheKey, out RepositoryVisibility cached))
        {
            return Result<RepositoryVisibility>.Ok(cached);
        }

        Result<RepositoryVisibility> result = await read();

        if (result is Result<RepositoryVisibility>.Success success)
        {
            memoryCache.Set(cacheKey, success.Value, VisibilityLifetime);
        }

        return result;
    }

    public async Task<Result<bool>> GetOrReadWriteAccessAsync(
        Uri apiBaseUrl,
        RepositorySlug slug,
        string author,
        Func<Task<Result<bool>>> read)
    {
        string cacheKey = $"write-access:{apiBaseUrl.Host}:{slug.FullPath}:{author}";

        if (memoryCache.TryGetValue(cacheKey, out bool cached))
        {
            return Result<bool>.Ok(cached);
        }

        Result<bool> result = await read();

        if (result is Result<bool>.Success success)
        {
            memoryCache.Set(cacheKey, success.Value, success.Value ? WriteAccessLifetime : NoWriteAccessLifetime);
        }

        return result;
    }
}
