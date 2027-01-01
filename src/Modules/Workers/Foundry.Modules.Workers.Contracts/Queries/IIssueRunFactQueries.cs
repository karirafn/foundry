namespace Foundry.Modules.Workers.Contracts.Queries;

public interface IIssueRunFactQueries
{
    /// <summary>
    /// The finished runs that worked on <paramref name="issueId"/>, oldest first. Runs of a role that does not claim its
    /// issue (the postmortem) are left out: they read the issue, they did not work on it.
    /// </summary>
    Task<IReadOnlyList<IssueRunFact>> GetIssueRunFactsAsync(Guid issueId, CancellationToken cancellationToken);
}

/// <summary>
/// One finished run of an issue as code recorded it. <paramref name="Outcome"/> is <c>completed</c> or <c>failed</c>;
/// <paramref name="FailureCategory"/> is the failure's category token; <paramref name="VerdictStatus"/> is
/// <c>done</c>, <c>needs_input</c>, <c>missing</c> or <c>invalid</c>, or <see langword="null"/> when none was read.
/// <paramref name="Friction"/> holds <c>category: note</c> lines. <paramref name="FailedToolLines"/> are the transcript's
/// failed tool lines, or <see langword="null"/> when the transcript no longer exists.
/// <paramref name="ReviewReasons"/> is empty unless the run is a review that requested changes.
/// </summary>
public sealed record IssueRunFact(
    Guid WorkerRunId,
    string Role,
    string Outcome,
    string? FailureCategory,
    string? VerdictStatus,
    IReadOnlyList<string> Friction,
    int? ToolErrorCount,
    decimal? CostUsd,
    DateTimeOffset EndedAt,
    IReadOnlyList<string>? FailedToolLines,
    IReadOnlyList<ReviewReason> ReviewReasons)
{
    public const string CompletedOutcome = "completed";
    public const string FailedOutcome = "failed";
}
