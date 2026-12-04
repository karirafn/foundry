using Foundry.Modules.Improvement.Contracts.Events;
using Foundry.Shared;

namespace Foundry.Modules.Improvement.Domain.Postmortems;

/// <summary>
/// Whether one finished issue's terminal entry gets a postmortem, and how it went. Recorded when the issue finishes as
/// either <see cref="PostmortemStatus.Skipped"/> or <see cref="PostmortemStatus.Requested"/>, then moved forward by its
/// run. A transition applies from any earlier status that has not ended, so an event that arrives late or twice changes
/// nothing; each transition that applies raises <see cref="PostmortemStatusChanged"/>.
/// </summary>
internal sealed class Postmortem : AggregateRoot<PostmortemId>
{
    // Private parameterless constructor for EF Core materialization.
    private Postmortem() : base(default)
    {
    }

    private Postmortem(PostmortemId id, Guid issueId, Guid transitionId, DateTimeOffset finishedAt, PostmortemStatus status)
        : base(id)
    {
        IssueId = issueId;
        TransitionId = transitionId;
        FinishedAt = finishedAt;
        Status = status;
    }

    public Guid IssueId { get; private set; }

    /// <summary>The terminal entry the record is for; <see langword="null"/> only on a backfilled record.</summary>
    public Guid? TransitionId { get; private set; }

    /// <summary>When the issue entered the terminal state the record is for.</summary>
    public DateTimeOffset FinishedAt { get; private set; }

    /// <summary>The postmortem run; <see langword="null"/> until a run is known.</summary>
    public Guid? WorkerRunId { get; private set; }

    public PostmortemStatus Status { get; private set; }

    /// <summary>Set only while <see cref="Status"/> is <see cref="PostmortemStatus.Skipped"/>.</summary>
    public PostmortemSkippedReason? SkippedReason { get; private set; }

    /// <summary>The run's failure category token; set only while <see cref="Status"/> is <see cref="PostmortemStatus.Failed"/>.</summary>
    public string? FailureCategory { get; private set; }

    public bool HasEnded => Status is PostmortemStatus.Skipped or PostmortemStatus.Completed or PostmortemStatus.Failed;

    public static Postmortem Request(PostmortemId id, Guid issueId, Guid transitionId, DateTimeOffset finishedAt)
    {
        Postmortem postmortem = new(id, issueId, transitionId, finishedAt, PostmortemStatus.Requested);
        postmortem.RaiseStatusChanged();
        return postmortem;
    }

    public static Postmortem Skip(
        PostmortemId id,
        Guid issueId,
        Guid transitionId,
        DateTimeOffset finishedAt,
        PostmortemSkippedReason reason)
    {
        Postmortem postmortem = new(id, issueId, transitionId, finishedAt, PostmortemStatus.Skipped) { SkippedReason = reason };
        postmortem.RaiseStatusChanged();
        return postmortem;
    }

    /// <summary>A Worker Slot was given to the postmortem and its run exists.</summary>
    public bool Claim(Guid workerRunId)
    {
        if (!CanMoveTo(PostmortemStatus.Claimed))
        {
            return false;
        }

        WorkerRunId = workerRunId;
        return MoveTo(PostmortemStatus.Claimed);
    }

    /// <summary>The run started its container.</summary>
    public bool Start(Guid workerRunId)
    {
        if (!CanMoveTo(PostmortemStatus.Running))
        {
            return false;
        }

        WorkerRunId ??= workerRunId;
        return MoveTo(PostmortemStatus.Running);
    }

    /// <summary>The run's verdict was taken in.</summary>
    public bool Complete(Guid workerRunId)
    {
        if (HasEnded)
        {
            return false;
        }

        WorkerRunId ??= workerRunId;
        return MoveTo(PostmortemStatus.Completed);
    }

    /// <summary>The run failed, or its verdict was rejected; <paramref name="category"/> is the failure category token.</summary>
    public bool Fail(Guid workerRunId, string category)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(category);

        if (HasEnded)
        {
            return false;
        }

        WorkerRunId ??= workerRunId;
        FailureCategory = category;
        return MoveTo(PostmortemStatus.Failed);
    }

    /// <summary>The issue or its repository stopped being tracked before the postmortem ran.</summary>
    public bool Drop()
    {
        if (HasEnded)
        {
            return false;
        }

        SkippedReason = PostmortemSkippedReason.IssueRemoved;
        return MoveTo(PostmortemStatus.Skipped);
    }

    // Requested, Claimed and Running are ordered by their enum values; an ended record never moves.
    private bool CanMoveTo(PostmortemStatus next) => !HasEnded && next > Status;

    private bool MoveTo(PostmortemStatus next)
    {
        Status = next;
        RaiseStatusChanged();
        return true;
    }

    private void RaiseStatusChanged() =>
        AddIntegrationEvent(new PostmortemStatusChanged(IssueId, PostmortemStatusTokenTable.Table.ToToken(Status), FinishedAt));
}
