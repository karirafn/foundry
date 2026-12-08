namespace Foundry.Modules.Issues.Contracts;

/// <summary>
/// An issue's person review as its transition log records it: every stay in <c>review</c>, oldest first, and when each
/// person's review feedback queued a revision (a <c>revision_queued</c> row with cause <c>review_feedback</c>), oldest
/// first.
/// </summary>
public sealed record PersonReviewHistory(
    IssueId IssueId,
    IReadOnlyList<PersonReviewStay> Stays,
    IReadOnlyList<DateTimeOffset> FeedbackAt);

/// <summary>
/// Consecutive <c>review</c> rows from <paramref name="EnteredAt"/>, the first row's entry, to <paramref name="LeftAt"/>,
/// the entry of the next row in another state, or <see langword="null"/> while the issue is still in review.
/// </summary>
public sealed record PersonReviewStay(DateTimeOffset EnteredAt, DateTimeOffset? LeftAt);
