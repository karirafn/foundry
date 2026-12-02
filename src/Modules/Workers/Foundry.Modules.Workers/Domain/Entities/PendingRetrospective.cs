namespace Foundry.Modules.Workers.Domain.Entities;

/// <summary>
/// A retrospective waiting for a free Worker Slot. Keyed by the audit it was requested for, so a redelivered request
/// adds nothing. Like a pending postmortem, it starts only when no queued issue claims the slot.
/// </summary>
public sealed class PendingRetrospective
{
    // Private parameterless constructor for EF Core materialization.
    private PendingRetrospective()
    {
    }

    public Guid AuditId { get; private set; }

    public DateTimeOffset RequestedAt { get; private set; }

    public static PendingRetrospective Request(Guid auditId, DateTimeOffset requestedAt) =>
        new() { AuditId = auditId, RequestedAt = requestedAt };
}
