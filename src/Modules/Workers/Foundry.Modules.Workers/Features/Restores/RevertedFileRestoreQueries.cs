using System.Diagnostics;

using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Runs;

using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Workers.Features.Restores;

internal sealed class RevertedFileRestoreQueries(DbContext db, IIssueIdQueries issueIdQueries) : IRevertedFileRestoreQueries
{
    public async Task<RevertedFileRestoreStatus> GetAsync(
        MonitoredRepositoryId repositoryId,
        int issueNumber,
        CancellationToken cancellationToken)
    {
        // SQLite cannot order by a DateTimeOffset column, and an issue has few requests, so the newest is found here.
        List<PendingRestore> restores = await db.Set<PendingRestore>()
            .AsNoTracking()
            .Where(p => p.RepositoryId == repositoryId && p.IssueNumber == issueNumber)
            .ToListAsync(cancellationToken);

        PendingRestore? newest = restores.MaxBy(p => p.RequestedAt);

        return newest switch
        {
            null => new RevertedFileRestoreStatus.None(),
            { Status: PendingRestoreStatus.Pending } => new RevertedFileRestoreStatus.Pending(newest.RequestedAt, newest.Files.Count),
            { Outcome: RevertedFilesRestoreOutcome.Pushed } => new RevertedFileRestoreStatus.None(),
            { Outcome: RevertedFilesRestoreOutcome.Refused refused } => new RevertedFileRestoreStatus.Refused(refused.Reasons),
            { Outcome: RevertedFilesRestoreOutcome.Failed failed } => new RevertedFileRestoreStatus.Failed(failed.Detail),
            _ => throw new UnreachableException($"Restore {newest.Id.Value} finished as {newest.Status} with no matching outcome."),
        };
    }

    public async Task<IReadOnlyList<RevertedFileOffer>> GetOffersAsync(
        MonitoredRepositoryId repositoryId,
        int issueNumber,
        IReadOnlyCollection<string> paths,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(paths);

        if (paths.Count == 0 || await issueIdQueries.FindAsync(repositoryId, issueNumber, cancellationToken) is not { } issueId)
        {
            return [];
        }

        List<WorkerRun> runs = await db.Set<WorkerRun>()
            .AsNoTracking()
            .Where(run => run.IssueId == issueId)
            .ToListAsync(cancellationToken);
        List<WorkerRun> newestFirst = [.. runs.Where(run => run.RevertedFiles.Count > 0).OrderByDescending(run => run.CreatedAt)];

        List<RevertedFileOffer> offers = [];
        foreach (string path in paths.Distinct(StringComparer.Ordinal))
        {
            if (Newest(newestFirst, path) is { } offer)
            {
                offers.Add(offer);
            }
        }

        return offers;
    }

    // The newest run that reverted the path decides: a run recorded before the gate reported identities offers nothing.
    private static RevertedFileOffer? Newest(List<WorkerRun> newestFirst, string path)
    {
        foreach (WorkerRun run in newestFirst)
        {
            if (run.RevertedFiles.FirstOrDefault(file => string.Equals(file.Path, path, StringComparison.Ordinal)) is not { } file)
            {
                continue;
            }

            if (file.Identity is not { } identity)
            {
                return null;
            }

            string? pullRequestUrl = run is CompletedRun completed ? completed.PullRequestUrl?.Value : null;
            return new RevertedFileOffer(
                file.Path,
                ReasonToken(file.Reason),
                file.SizeBytes,
                identity.Sha256,
                identity.BlobId,
                identity.Mode,
                identity.RestoredBlobId,
                ProviderUrls.FileUrl(pullRequestUrl, identity.Commit, file.Path));
        }

        return null;
    }

    private static string ReasonToken(RevertedFileReason reason) => reason switch
    {
        RevertedFileReason.Oversized => "oversized",
        RevertedFileReason.Binary => "binary",
        _ => throw new UnreachableException($"Unknown {nameof(RevertedFileReason)}: {reason}"),
    };
}
