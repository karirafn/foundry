namespace Foundry.Modules.Improvement.Contracts;

/// <summary>
/// One audit as the dashboard shows it, returned by the retrospective schedule and pushed as <c>AuditUpdated</c>.
/// <paramref name="Status"/> is <c>requested</c>, <c>claimed</c>, <c>running</c>, <c>completed</c> or <c>failed</c>;
/// <paramref name="Result"/> folds it into <c>running</c>, <c>completed</c> or <c>failed</c>.
/// <paramref name="SourceHost"/> is the provider host of the audit's source repository, <see langword="null"/> when it has
/// none or the repository is not eligible. <paramref name="SourceUnavailableReason"/> says why the run reads the packet
/// only. <paramref name="Counts"/> is set only once the audit completed.
/// </summary>
public sealed record AuditSnapshot(
    string Status,
    string Result,
    DateTimeOffset StartedAt,
    DateTimeOffset? ClaimedAt,
    DateTimeOffset? RunStartedAt,
    DateTimeOffset? EndedAt,
    Guid? WorkerRunId,
    string? SourceHost,
    string? SourceUnavailableReason,
    string? FailureCategory,
    AuditSnapshotCounts? Counts);

/// <summary>What a completed audit's verdict changed.</summary>
public sealed record AuditSnapshotCounts(int New, int Resighted, int Withdrawn, int Reverts, int Dropped);
