using Foundry.Modules.Issues.Contracts;

namespace Foundry.Modules.Workers.Domain.Entities;

/// <summary>
/// A postmortem waiting for a free Worker Slot. Keyed by the terminal entry it was requested for, so a redelivered
/// request adds nothing. A pending postmortem starts only when no queued issue claims the slot.
/// </summary>
public sealed class PendingPostmortem
{
    // Private parameterless constructor for EF Core materialization.
    private PendingPostmortem()
    {
    }

    public Guid TransitionId { get; private set; }

    public IssueId IssueId { get; private set; }

    public DateTimeOffset RequestedAt { get; private set; }

    public static PendingPostmortem Request(Guid transitionId, IssueId issueId, DateTimeOffset requestedAt) =>
        new() { TransitionId = transitionId, IssueId = issueId, RequestedAt = requestedAt };
}
