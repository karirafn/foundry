namespace Foundry.Modules.Issues.Contracts;

public interface IDispatchQueueQueries
{
    /// <summary>
    /// Whether a queued issue waits on an eligible repository that no dispatch pause holds. Read-only: unlike a claim, it
    /// reads no provider and moves no issue, and work waiting only for a free slot still counts as a candidate.
    /// </summary>
    Task<bool> HasDispatchCandidateAsync(CancellationToken cancellationToken);
}
