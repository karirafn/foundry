namespace Foundry.Modules.Workers.Contracts.Queries;

/// <summary>
/// A review run that approved an issue's change: <paramref name="Outcome"/> is
/// <see cref="ReviewVerdictOutcome.Approved"/> or <see cref="ReviewVerdictOutcome.ApprovedForPerson"/>.
/// <paramref name="NextReviewCompletedAt"/> is when the issue's next review run completed, whatever its outcome, or
/// <see langword="null"/> when none has. A carried approval (ADR 0113) ran no review, so it is neither an approval here
/// nor a next review.
/// </summary>
public sealed record ReviewApproval(
    Guid IssueId,
    WorkerRunId RunId,
    DateTimeOffset CompletedAt,
    ReviewVerdictOutcome Outcome,
    DateTimeOffset? NextReviewCompletedAt);
