using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Shared;

using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Workers.Features.Checks;

internal sealed class ChecksRunQueries(DbContext dbContext) : IChecksRunQueries
{
    public async Task<ChecksRunSnapshot?> GetAsync(ChecksRunId id, CancellationToken cancellationToken)
    {
        ChecksRun? run = await dbContext.Set<ChecksRun>()
            .AsNoTracking()
            .FirstOrDefaultAsync(r => r.Id == id, cancellationToken);

        return run is null ? null : ToSnapshot(run);
    }

    public async Task<ChecksRunSnapshot?> FindAsync(
        MonitoredRepositoryId repositoryId,
        string headCommit,
        CancellationToken cancellationToken)
    {
        if (!CommitSha.TryFrom(headCommit, out CommitSha commit))
        {
            return null;
        }

        ChecksRun? run = await dbContext.Set<ChecksRun>()
            .AsNoTracking()
            .FirstOrDefaultAsync(r => r.RepositoryId == repositoryId && r.HeadCommit == commit, cancellationToken);

        return run is null ? null : ToSnapshot(run);
    }

    public async Task<ChecksRunSnapshot?> FindNewestAsync(
        MonitoredRepositoryId repositoryId,
        int issueNumber,
        CancellationToken cancellationToken)
    {
        // Ordered in memory: SQLite cannot order by a DateTimeOffset column.
        List<ChecksRun> runs = await dbContext.Set<ChecksRun>()
            .AsNoTracking()
            .Where(r => r.RepositoryId == repositoryId && r.IssueNumber == issueNumber)
            .ToListAsync(cancellationToken);

        ChecksRun? newest = runs.MaxBy(r => r.RequestedAt);
        return newest is null ? null : ToSnapshot(newest);
    }

    private static ChecksRunSnapshot ToSnapshot(ChecksRun run) => new(
        run.Id,
        run.RepositoryId.Value,
        run.IssueNumber,
        run.Branch.Value,
        run.HeadCommit.Value,
        run.RequestedAt,
        StateOf(run));

    private static ChecksRunState StateOf(ChecksRun run) => run switch
    {
        { Status: ChecksRunStatus.Queued } => new ChecksRunState.Queued(),
        { Status: ChecksRunStatus.Running, StartedAt: { } startedAt } => new ChecksRunState.Running(startedAt),
        {
            Status: ChecksRunStatus.Finished,
            Result: { } result,
            StartedAt: { } startedAt,
            FinishedAt: { } finishedAt,
            LogTail: { } logTail,
        } => new ChecksRunState.Finished(result, finishedAt, finishedAt - startedAt, logTail),
        _ => throw new InvalidOperationException($"Checks run {run.Id.Value} is {run.Status} without the data that state needs."),
    };
}
