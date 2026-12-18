namespace Foundry.Modules.Workers.Contracts.Queries;

/// <summary>
/// One worker run of an issue, as the issue's history shows it. <c>Role</c> and <c>State</c> use the tokens of
/// <see cref="WorkerRunDetail"/>; <c>Kind</c> is <see langword="null"/> for a run recorded before runs kept it.
/// <c>StartedAt</c> is <see langword="null"/> until the run's container starts, and for a run that never started one
/// (a carried-over review, a bootstrap failure). <c>EndedAt</c> is the container's exit for a run still publishing,
/// else when it completed or failed, and <see langword="null"/> while it starts or runs. The telemetry is
/// <see langword="null"/> unless the run completed or failed with a result summary; <c>InputTokens</c> is billable
/// input. <c>FailureCategory</c> is set on a failed run only. <c>HasStoredLog</c> is whether the run's log can be
/// read: a Run Transcript is stored, or the run kept its container output. <c>CarriedFromRunId</c> is set on a review
/// run that completed by carrying an earlier approval to an unchanged patch, and names the review that judged it.
/// </summary>
public sealed record IssueRunSummary(
    WorkerRunId WorkerRunId,
    string Role,
    string? Kind,
    string State,
    DateTimeOffset CreatedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? EndedAt,
    long? DurationMs,
    decimal? TotalCostUsd,
    long? InputTokens,
    int? OutputTokens,
    string? Model,
    string? Effort,
    string? FailureCategory,
    bool HasStoredLog,
    WorkerRunId? CarriedFromRunId = null);
