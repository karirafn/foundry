using Foundry.Modules.Improvement.Domain.Packet;
using Foundry.Shared;

namespace Foundry.Modules.Improvement.Domain.Audits;

/// <summary>
/// One retrospective over Foundry: opened as <see cref="AuditStatus.Requested"/> with its Metrics Packet and its input,
/// claimed when its run takes a Worker Slot, running once the run starts its container, and ended when the run
/// completes or fails. A transition applies only from an earlier status that has not ended, so an event that arrives
/// late or twice changes nothing and returns <see langword="false"/>. It is running while <see cref="EndedAt"/> is
/// <see langword="null"/>, and at most one audit runs at a time.
/// </summary>
internal sealed class Audit : AggregateRoot<AuditId>
{
    /// <summary>The longest summary a retrospective verdict may return.</summary>
    public const int SummaryMaxLength = 500;

    // Private parameterless constructor for EF Core materialization.
    private Audit() : base(default)
    {
    }

    private Audit(AuditId id, MetricsPacketId packetId, AuditInput input, DateTimeOffset startedAt) : base(id)
    {
        PacketId = packetId;
        Input = input;
        StartedAt = startedAt;
        Status = AuditStatus.Requested;
    }

    public MetricsPacketId PacketId { get; private set; }

    public AuditInput Input { get; private set; } = null!;

    public DateTimeOffset StartedAt { get; private set; }

    public AuditStatus Status { get; private set; }

    /// <summary>The retrospective run; <see langword="null"/> until it is claimed or starts.</summary>
    public Guid? WorkerRunId { get; private set; }

    /// <summary>When the run took a Worker Slot; <see langword="null"/> until then, and on an audit recorded before claims were.</summary>
    public DateTimeOffset? ClaimedAt { get; private set; }

    /// <summary>When the run started its container.</summary>
    public DateTimeOffset? RunStartedAt { get; private set; }

    /// <summary>The Foundry commit whose source the run read; <see langword="null"/> when it read the packet only.</summary>
    public string? Commit { get; private set; }

    /// <summary>Why the run read the packet only: one of the <c>SourceUnavailableReasons</c> tokens.</summary>
    public string? SourceUnavailableReason { get; private set; }

    public DateTimeOffset? EndedAt { get; private set; }

    public string? FailureCategory { get; private set; }

    /// <summary>The run's failure text; <see langword="null"/> unless the audit failed, and on an audit that failed before reasons were kept.</summary>
    public string? FailureReason { get; private set; }

    /// <summary><see langword="null"/> until the audit completes.</summary>
    public AuditCounts? Counts { get; private set; }

    /// <summary>The verdict's account of the audit; <see langword="null"/> until it completes, and on an audit completed before summaries were kept.</summary>
    public string? Summary { get; private set; }

    /// <summary>What slowed the audit, as its verdict reported it; empty until it completes.</summary>
    public IReadOnlyList<AuditFriction> Friction { get; private set; } = [];

    /// <summary>The status the audit was in when it failed; <see langword="null"/> unless it failed.</summary>
    public AuditStatus? FailedDuring { get; private set; }

    public bool IsRunning => EndedAt is null;

    private bool HasEnded => Status is AuditStatus.Completed or AuditStatus.Failed;

    public static Audit Open(AuditId id, MetricsPacketId packetId, AuditInput input, DateTimeOffset startedAt)
    {
        ArgumentNullException.ThrowIfNull(input);
        return new Audit(id, packetId, input, startedAt);
    }

    /// <summary>A Worker Slot was given to the audit's run and the run exists.</summary>
    public bool Claim(Guid workerRunId, DateTimeOffset claimedAt)
    {
        if (!CanMoveTo(AuditStatus.Claimed))
        {
            return false;
        }

        WorkerRunId = workerRunId;
        ClaimedAt = claimedAt;
        Status = AuditStatus.Claimed;
        return true;
    }

    /// <summary>Records the started run, its source and when its container started.</summary>
    public bool Begin(Guid workerRunId, string? commit, string? sourceUnavailableReason, DateTimeOffset runStartedAt)
    {
        if (!CanMoveTo(AuditStatus.Running))
        {
            return false;
        }

        WorkerRunId = workerRunId;
        Commit = commit;
        SourceUnavailableReason = commit is null ? sourceUnavailableReason : null;
        RunStartedAt = runStartedAt;
        Status = AuditStatus.Running;
        return true;
    }

    /// <summary>Ends the audit with its verdict's summary, friction and counts.</summary>
    public bool Complete(
        Guid workerRunId,
        string? commit,
        string summary,
        IReadOnlyList<AuditFriction> friction,
        AuditCounts counts,
        DateTimeOffset completedAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(summary);
        ArgumentNullException.ThrowIfNull(friction);
        ArgumentNullException.ThrowIfNull(counts);

        if (summary.Length > SummaryMaxLength)
        {
            throw new ArgumentException($"An audit summary holds at most {SummaryMaxLength} characters.", nameof(summary));
        }

        if (HasEnded)
        {
            return false;
        }

        WorkerRunId ??= workerRunId;
        Commit = commit ?? Commit;
        Summary = summary;
        Friction = [.. friction];
        Counts = counts;
        Status = AuditStatus.Completed;
        EndedAt = completedAt;
        return true;
    }

    /// <summary>
    /// Ends the audit as failed; <paramref name="category"/> is the failure category token and <paramref name="reason"/>
    /// the run's failure text, kept as <see langword="null"/> when blank.
    /// </summary>
    public bool Fail(Guid workerRunId, string category, string? reason, DateTimeOffset failedAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(category);

        if (HasEnded)
        {
            return false;
        }

        WorkerRunId ??= workerRunId;
        FailureCategory = category;
        FailureReason = string.IsNullOrWhiteSpace(reason) ? null : reason;
        FailedDuring = Status;
        Status = AuditStatus.Failed;
        EndedAt = failedAt;
        return true;
    }

    // Requested, Claimed and Running are ordered by their enum values; an ended audit never moves.
    private bool CanMoveTo(AuditStatus next) => !HasEnded && next > Status;
}
