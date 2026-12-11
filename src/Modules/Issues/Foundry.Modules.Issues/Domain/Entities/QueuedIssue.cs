using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;

namespace Foundry.Modules.Issues.Domain.Entities;

/// <summary>
/// Intermediate abstract base for issue states that can be claimed by a worker.
/// Carries the polymorphic dispatch members shared by all queued variants.
/// </summary>
public abstract class QueuedIssue : Issue, IDispatchOrderCandidate
{
    // Private parameterless constructor for EF Core materialization.
    private protected QueuedIssue()
    {
    }

    protected QueuedIssue(IssueId id, DateTimeOffset enteredStateAt) : base(id, enteredStateAt)
    {
    }

    /// <summary>
    /// Priority rank used for dispatch ordering. Lower rank = higher priority.
    /// </summary>
    public abstract int TierRank { get; }

    /// <summary>
    /// The branch name the worker should operate on, or <see langword="null"/> for a run that gets no branch (triage).
    /// </summary>
    public abstract BranchName? DispatchBranchName { get; }

    /// <summary>
    /// The dispatch context describing the nature of the work (fresh, revision, continuation, or triage).
    /// </summary>
    public abstract DispatchContext Context { get; }

    /// <summary>
    /// Whether this queue entry resumes a round an operator closed with Continue without answer (ADR 0096); its run
    /// refuses a <c>needs_input</c> verdict. Only the run started this way is restricted.
    /// </summary>
    public bool ContinuedWithoutAnswer { get; private protected set; }

    /// <summary>
    /// Transitions the issue to its in-progress state at <paramref name="claimedAt"/>, assigning the given worker run.
    /// </summary>
    public abstract Issue Claim(WorkerRunId workerRunId, DateTimeOffset claimedAt);
}
