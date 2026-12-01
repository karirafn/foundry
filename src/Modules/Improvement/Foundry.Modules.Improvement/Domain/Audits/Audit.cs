using Foundry.Modules.Improvement.Domain.Packet;
using Foundry.Shared;

namespace Foundry.Modules.Improvement.Domain.Audits;

/// <summary>
/// One retrospective over Foundry: opened with its Metrics Packet and its input, begun when its run starts, and ended
/// when the run completes or fails. It is running while <see cref="EndedAt"/> is <see langword="null"/>, and at most one
/// audit runs at a time.
/// </summary>
internal sealed class Audit : AggregateRoot<AuditId>
{
    // Private parameterless constructor for EF Core materialization.
    private Audit() : base(default)
    {
    }

    private Audit(AuditId id, MetricsPacketId packetId, AuditInput input, DateTimeOffset startedAt) : base(id)
    {
        PacketId = packetId;
        Input = input;
        StartedAt = startedAt;
    }

    public MetricsPacketId PacketId { get; private set; }

    public AuditInput Input { get; private set; } = null!;

    public DateTimeOffset StartedAt { get; private set; }

    /// <summary>The retrospective run; <see langword="null"/> until it starts.</summary>
    public Guid? WorkerRunId { get; private set; }

    /// <summary>The Foundry commit whose source the run read; <see langword="null"/> when it read the packet only.</summary>
    public string? Commit { get; private set; }

    /// <summary>Why the run read the packet only: one of the <c>SourceUnavailableReasons</c> tokens.</summary>
    public string? SourceUnavailableReason { get; private set; }

    public DateTimeOffset? EndedAt { get; private set; }

    public AuditResult? Result { get; private set; }

    public string? FailureCategory { get; private set; }

    /// <summary><see langword="null"/> until the audit completes.</summary>
    public AuditCounts? Counts { get; private set; }

    public bool IsRunning => EndedAt is null;

    public static Audit Open(AuditId id, MetricsPacketId packetId, AuditInput input, DateTimeOffset startedAt)
    {
        ArgumentNullException.ThrowIfNull(input);
        return new Audit(id, packetId, input, startedAt);
    }

    /// <summary>Records the started run and its source; returns <see langword="false"/> and changes nothing once ended.</summary>
    public bool Begin(Guid workerRunId, string? commit, string? sourceUnavailableReason)
    {
        if (!IsRunning)
        {
            return false;
        }

        WorkerRunId = workerRunId;
        Commit = commit;
        SourceUnavailableReason = commit is null ? sourceUnavailableReason : null;
        return true;
    }

    /// <summary>Ends the audit with its verdict's counts; returns <see langword="false"/> and changes nothing once ended.</summary>
    public bool Complete(Guid workerRunId, string? commit, AuditCounts counts, DateTimeOffset completedAt)
    {
        ArgumentNullException.ThrowIfNull(counts);

        if (!IsRunning)
        {
            return false;
        }

        WorkerRunId ??= workerRunId;
        Commit = commit ?? Commit;
        Counts = counts;
        Result = AuditResult.Completed;
        EndedAt = completedAt;
        return true;
    }

    /// <summary>Ends the audit as failed; returns <see langword="false"/> and changes nothing once ended.</summary>
    public bool Fail(Guid workerRunId, string category, DateTimeOffset failedAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(category);

        if (!IsRunning)
        {
            return false;
        }

        WorkerRunId ??= workerRunId;
        FailureCategory = category;
        Result = AuditResult.Failed;
        EndedAt = failedAt;
        return true;
    }
}
