using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Commands;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Shared;

using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Workers.Features.Checks;

/// <summary>
/// Records Checks Run requests, one run per repository and commit, and wakes the <see cref="ChecksRunDispatcher"/>,
/// which runs them off the caller's loop.
/// </summary>
internal sealed class ChecksRunRequests(
    DbContext dbContext,
    ChecksRunDispatcher dispatcher,
    TimeProvider timeProvider) : IChecksRunner
{
    public async Task<ChecksRunId> RequestAsync(
        MonitoredRepositoryId repositoryId,
        int issueNumber,
        string branchName,
        string headCommit,
        CancellationToken cancellationToken)
    {
        ChecksRun run = ChecksRun.Request(
            repositoryId,
            issueNumber,
            BranchName.From(branchName),
            CommitSha.From(headCommit),
            timeProvider.GetUtcNow());

        if (await ExistingIdAsync(repositoryId, run.HeadCommit, cancellationToken) is { } existing)
        {
            return existing;
        }

        dbContext.Set<ChecksRun>().Add(run);

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // A concurrent request may have recorded the commit's run first, so the unique index refused this one; any
            // other failure finds no run and is rethrown.
            dbContext.Entry(run).State = EntityState.Detached;
            if (await ExistingIdAsync(repositoryId, run.HeadCommit, cancellationToken) is { } winner)
            {
                return winner;
            }

            throw;
        }

        dispatcher.Wake();
        return run.Id;
    }

    public async Task<ChecksRunAgainOutcome> RunAgainAsync(ChecksRunId id, CancellationToken cancellationToken)
    {
        ChecksRun? run = await dbContext.Set<ChecksRun>().FirstOrDefaultAsync(r => r.Id == id, cancellationToken);

        if (run is null)
        {
            return ChecksRunAgainOutcome.NotFound;
        }

        if (!run.RunAgain())
        {
            return ChecksRunAgainOutcome.NotCouldNotRun;
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        dispatcher.Wake();
        return ChecksRunAgainOutcome.Queued;
    }

    private async Task<ChecksRunId?> ExistingIdAsync(
        MonitoredRepositoryId repositoryId,
        CommitSha headCommit,
        CancellationToken cancellationToken)
    {
        List<ChecksRunId> existing = await dbContext.Set<ChecksRun>()
            .AsNoTracking()
            .Where(r => r.RepositoryId == repositoryId && r.HeadCommit == headCommit)
            .Select(r => r.Id)
            .Take(1)
            .ToListAsync(cancellationToken);

        return existing.Count == 0 ? null : existing[0];
    }
}
