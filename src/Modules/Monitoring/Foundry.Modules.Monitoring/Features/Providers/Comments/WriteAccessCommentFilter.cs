using Foundry.Modules.Monitoring.Features.Providers.Feedback;
using Foundry.Modules.Monitoring.Infrastructure;
using Foundry.Shared;

using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Monitoring.Features.Providers.Comments;

/// <summary>
/// In a public or internal repository, keeps only comments whose author has write access; in a private one every
/// commenter counts, because access to it is itself granted. A failed lookup fails the whole read, so no comment is
/// dropped and a later read picks it up.
/// </summary>
internal sealed partial class WriteAccessCommentFilter(
    WriteAccessCache cache,
    ILogger<WriteAccessCommentFilter> logger)
{
    /// <param name="needsWriteAccess">
    /// Whether the rule decides a comment; a comment it does not decide is kept without a lookup.
    /// </param>
    /// <param name="subject">The issue or pull request the comments are on, for the log line.</param>
    public async Task<Result<IReadOnlyList<ProviderComment>>> ApplyAsync(
        IReadOnlyList<ProviderComment> comments,
        IWriteAccessReader reader,
        Func<ProviderComment, bool> needsWriteAccess,
        string subject,
        CancellationToken cancellationToken)
    {
        if (!comments.Any(needsWriteAccess))
        {
            return Result<IReadOnlyList<ProviderComment>>.Ok(comments);
        }

        Result<RepositoryVisibility> visibilityResult = await cache.GetOrReadVisibilityAsync(
            reader.ApiBaseUrl, reader.Slug, () => reader.ReadVisibilityAsync(cancellationToken));

        if (visibilityResult is not Result<RepositoryVisibility>.Success visibility)
        {
            return Result<IReadOnlyList<ProviderComment>>.Fail(
                ((Result<RepositoryVisibility>.Failure)visibilityResult).Error);
        }

        if (visibility.Value is RepositoryVisibility.Private)
        {
            return Result<IReadOnlyList<ProviderComment>>.Ok(comments);
        }

        List<ProviderComment> kept = [];
        int excluded = 0;

        foreach (ProviderComment comment in comments)
        {
            if (!needsWriteAccess(comment))
            {
                kept.Add(comment);
                continue;
            }

            if (reader.AuthorKey(comment) is not { } authorKey)
            {
                excluded++;
                continue;
            }

            Result<bool> accessResult = await cache.GetOrReadWriteAccessAsync(
                reader.ApiBaseUrl,
                reader.Slug,
                authorKey,
                () => reader.HasWriteAccessAsync(authorKey, cancellationToken));

            if (accessResult is not Result<bool>.Success access)
            {
                return Result<IReadOnlyList<ProviderComment>>.Fail(((Result<bool>.Failure)accessResult).Error);
            }

            if (access.Value)
            {
                kept.Add(comment);
            }
            else
            {
                excluded++;
            }
        }

        if (excluded > 0)
        {
            LogExcluded(reader.Slug.FullPath, subject, excluded);
        }

        return Result<IReadOnlyList<ProviderComment>>.Ok(kept);
    }

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Excluded {ExcludedCount} comment(s) on {Repository} {Subject} by people without write access")]
    private partial void LogExcluded(string repository, string subject, int excludedCount);
}
