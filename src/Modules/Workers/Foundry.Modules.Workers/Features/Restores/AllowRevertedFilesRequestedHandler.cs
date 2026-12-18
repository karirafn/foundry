using Foundry.Modules.Issues.Contracts.Events;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Commands;
using Foundry.Modules.Workers.Contracts.Events;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Shared;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Workers.Features.Restores;

/// <summary>
/// Turns a person's Allow reverted files request into a restore. Each file's bytes are resolved from the issue's run
/// records, never from the request. A path with no recorded identity refuses the whole request as
/// <see cref="RevertedFileRestoreRefusalReason.BlobUnreachable"/> without running the Publisher, as any failed check
/// refuses it; while the issue already has a pending restore, the request is left to it.
/// </summary>
[IntegrationEventHandlerIdentity("Workers.AllowRevertedFilesRequested")]
internal sealed class AllowRevertedFilesRequestedHandler(
    IRevertedFileRestoreQueries restoreQueries,
    IRevertedFileRestorer restorer,
    IIntegrationEventDispatcher integrationEventDispatcher,
    DbContext dbContext,
    TimeProvider timeProvider,
    ILogger<AllowRevertedFilesRequestedHandler> logger) : IIntegrationEventHandler<AllowRevertedFilesRequested>
{
    public async Task HandleAsync(AllowRevertedFilesRequested @event, CancellationToken cancellationToken)
    {
        IReadOnlyList<RevertedFileOffer> offers = await restoreQueries.GetOffersAsync(
            @event.RepositoryId,
            @event.IssueNumber,
            @event.Paths,
            cancellationToken);
        HashSet<string> resolved = [.. offers.Select(offer => offer.Path)];
        List<string> unresolved = [.. @event.Paths.Distinct(StringComparer.Ordinal).Where(path => !resolved.Contains(path))];

        if (unresolved.Count == 0)
        {
            await restorer.RequestAsync(
                @event.RepositoryId,
                @event.IssueNumber,
                @event.BranchName,
                @event.ExpectedHeadSha,
                [.. offers.Select(offer => new RevertedFileRestoreFile(offer.Path, offer.BlobId, offer.Sha256, offer.Mode, offer.RestoredBlobId))],
                cancellationToken);
            return;
        }

        foreach (string path in unresolved)
        {
            logger.LogWarning(
                "Issue #{IssueNumber} of repository {RepositoryId} asked to allow {Path}, but no run of the issue recorded its identity; the request is refused.",
                @event.IssueNumber,
                @event.RepositoryId.Value,
                path);
        }

        if (await restoreQueries.GetAsync(@event.RepositoryId, @event.IssueNumber, cancellationToken) is RevertedFileRestoreStatus.Pending)
        {
            logger.LogInformation(
                "Issue #{IssueNumber} of repository {RepositoryId} already has a pending restore; the refused request is not recorded.",
                @event.IssueNumber,
                @event.RepositoryId.Value);
            return;
        }

        List<RevertedFileRestoreRefusal> refusals =
            [.. unresolved.Select(path => new RevertedFileRestoreRefusal(RevertedFileRestoreRefusalReason.BlobUnreachable, path))];
        dbContext.Set<PendingRestore>().Add(PendingRestore.RefuseUnresolved(
            @event.RepositoryId,
            @event.IssueNumber,
            BranchName.From(@event.BranchName),
            CommitSha.From(@event.ExpectedHeadSha),
            refusals,
            timeProvider.GetUtcNow()));
        await integrationEventDispatcher.DispatchAsync(
            [new RevertedFilesRestoreCompleted(@event.RepositoryId, @event.IssueNumber, new RevertedFilesRestoreOutcome.Refused(refusals))],
            cancellationToken);
        await dbContext.SaveChangesAsync(cancellationToken);
    }
}
