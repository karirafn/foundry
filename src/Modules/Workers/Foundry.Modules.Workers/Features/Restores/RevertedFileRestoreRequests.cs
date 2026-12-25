using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Commands;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Shared;

using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Workers.Features.Restores;

/// <summary>
/// Records a person's restore request as the issue's one pending restore and wakes the
/// <see cref="RevertedFileRestorer"/>, which runs it off the caller's loop.
/// </summary>
internal sealed class RevertedFileRestoreRequests(
    DbContext dbContext,
    RevertedFileRestorer restorer,
    TimeProvider timeProvider) : IRevertedFileRestorer
{
    public async Task<RevertedFileRestoreId> RequestAsync(
        MonitoredRepositoryId repositoryId,
        int issueNumber,
        string branchName,
        string expectedHeadSha,
        IReadOnlyList<RevertedFileRestoreFile> files,
        CancellationToken cancellationToken)
    {
        PendingRestore restore = PendingRestore.Request(
            repositoryId,
            issueNumber,
            BranchName.From(branchName),
            CommitSha.From(expectedHeadSha),
            files,
            timeProvider.GetUtcNow());

        if (await PendingIdAsync(repositoryId, issueNumber, cancellationToken) is { } pending)
        {
            return pending;
        }

        dbContext.Set<PendingRestore>().Add(restore);

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // A concurrent request may have recorded the issue's pending restore first, so the unique index refused this
            // one; any other failure finds no pending restore and is rethrown.
            dbContext.Entry(restore).State = EntityState.Detached;
            if (await PendingIdAsync(repositoryId, issueNumber, cancellationToken) is { } winner)
            {
                return winner;
            }

            throw;
        }

        restorer.Wake();
        return restore.Id;
    }

    private async Task<RevertedFileRestoreId?> PendingIdAsync(
        MonitoredRepositoryId repositoryId,
        int issueNumber,
        CancellationToken cancellationToken)
    {
        List<RevertedFileRestoreId> pending = await dbContext.Set<PendingRestore>()
            .AsNoTracking()
            .Where(p => p.RepositoryId == repositoryId
                && p.IssueNumber == issueNumber
                && p.Status == PendingRestoreStatus.Pending)
            .Select(p => p.Id)
            .Take(1)
            .ToListAsync(cancellationToken);

        return pending.Count == 0 ? null : pending[0];
    }
}
