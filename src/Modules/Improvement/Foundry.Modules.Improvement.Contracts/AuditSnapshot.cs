namespace Foundry.Modules.Improvement.Contracts;

/// <summary>
/// One audit as the dashboard shows it, returned by the retrospective schedule and pushed as <c>AuditUpdated</c>.
/// <paramref name="Status"/> is <c>requested</c>, <c>claimed</c>, <c>running</c>, <c>completed</c> or <c>failed</c>;
/// <paramref name="Result"/> folds it into <c>running</c>, <c>completed</c> or <c>failed</c>.
/// <paramref name="SourceHost"/> is the provider host of the audit's source repository, <see langword="null"/> when it has
/// none or the repository is not eligible. <paramref name="SourceUnavailableReason"/> says why the run reads the packet
/// only. <paramref name="Counts"/> is set only once the audit completed.
/// <paramref name="Summary"/> is the verdict's account of the audit: <see langword="null"/> until it completed, and on an
/// audit completed before summaries were kept. It is model-written text, so a client renders it as text only, never as
/// markup. <paramref name="Friction"/> is what slowed the audit, empty until it completed.
/// <paramref name="FailedDuring"/> is the status a failed audit was in when it failed (<c>requested</c>, <c>claimed</c> or
/// <c>running</c>), and <see langword="null"/> for an audit that did not fail.
/// <paramref name="FailureReason"/> is the run's failure text for a failed audit, and <see langword="null"/> for any other
/// audit and for one that failed before reasons were kept. It is plain text, so a client renders it as text only, never
/// as markup.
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
    AuditSnapshotCounts? Counts,
    string? Summary,
    IReadOnlyList<AuditSnapshotFriction> Friction,
    string? FailedDuring,
    string? FailureReason);

/// <summary>What a completed audit's verdict changed.</summary>
public sealed record AuditSnapshotCounts(int New, int Resighted, int Withdrawn, int Reverts, int Dropped);

/// <summary>
/// One thing that slowed an audit: its friction <paramref name="Category"/> token and a <paramref name="Note"/>. The note
/// is model-written text, so a client renders it as text only, never as markup.
/// </summary>
public sealed record AuditSnapshotFriction(string Category, string Note);
