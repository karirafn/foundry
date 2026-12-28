using Foundry.Modules.Monitoring.Infrastructure;
using Foundry.Shared;

namespace Foundry.Modules.Monitoring.Features.Providers.Comments;

/// <summary>
/// Whether a run may use an issue's title and description. In a private repository always, without reading the
/// history; in a public or internal one only when the latest change to them was made by someone with write access or a
/// GitHub App, or someone with write access added the trigger label later than that change. A failed read fails, so
/// it never accepts the text.
/// </summary>
internal sealed class IssueTextAcceptance(WriteAccessCache cache)
{
    public async Task<Result<bool>> IsAcceptedAsync(
        IWriteAccessReader reader,
        Func<Task<Result<IssueTextHistory>>> readHistory,
        CancellationToken cancellationToken)
    {
        Result<RepositoryVisibility> visibilityResult = await cache.GetOrReadVisibilityAsync(
            reader.ApiBaseUrl, reader.Slug, () => reader.ReadVisibilityAsync(cancellationToken));

        if (visibilityResult is not Result<RepositoryVisibility>.Success visibility)
        {
            return Result<bool>.Fail(((Result<RepositoryVisibility>.Failure)visibilityResult).Error);
        }

        if (visibility.Value is RepositoryVisibility.Private)
        {
            return Result<bool>.Ok(true);
        }

        Result<IssueTextHistory> historyResult = await readHistory();

        if (historyResult is not Result<IssueTextHistory>.Success history)
        {
            return Result<bool>.Fail(((Result<IssueTextHistory>.Failure)historyResult).Error);
        }

        TextEvent change = history.Value.LatestTextChange;

        Result<bool> changedWithWriteAccess = change.Actor switch
        {
            TextActor.App => Result<bool>.Ok(true),
            TextActor.Person person => await HasWriteAccessAsync(reader, person, cancellationToken),
            _ => Result<bool>.Ok(false),
        };

        if (changedWithWriteAccess is not Result<bool>.Success { Value: false })
        {
            return changedWithWriteAccess;
        }

        // A GitHub App's label is automation, not a person's approval, so only a person's label accepts the text.
        return history.Value.LatestTriggerLabel is { Actor: TextActor.Person labeller } label && label.At > change.At
            ? await HasWriteAccessAsync(reader, labeller, cancellationToken)
            : Result<bool>.Ok(false);
    }

    private Task<Result<bool>> HasWriteAccessAsync(
        IWriteAccessReader reader,
        TextActor.Person person,
        CancellationToken cancellationToken) =>
        cache.GetOrReadWriteAccessAsync(
            reader.ApiBaseUrl,
            reader.Slug,
            person.Key,
            () => reader.HasWriteAccessAsync(person.Key, cancellationToken));
}
