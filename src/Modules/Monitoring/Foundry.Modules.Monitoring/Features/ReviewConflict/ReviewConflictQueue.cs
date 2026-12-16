using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;

namespace Foundry.Modules.Monitoring.Features.ReviewConflict;

/// <summary>
/// One repository's <see cref="ReviewConflictCheck"/> rows and the rule that serializes conflict fixes: pull requests
/// waiting in review are checked oldest-first by when they entered review, and only one conflicting pull request per
/// repository holds the slot whose fix is in flight. The holder keeps the slot until its issue leaves the review cycle
/// (<see cref="IReviewCycleQueries"/>): it merges, closes, or leaves review for any cause other than its own fix. It is
/// not persisted itself: the check builds it from the rows it loads and adds or removes the rows it returns.
/// </summary>
internal sealed class ReviewConflictQueue
{
    private readonly Dictionary<int, ReviewConflictCheck> _rows;

    private ReviewConflictQueue(MonitoredRepositoryId repositoryId, Dictionary<int, ReviewConflictCheck> rows)
    {
        RepositoryId = repositoryId;
        _rows = rows;
    }

    public MonitoredRepositoryId RepositoryId { get; }

    /// <summary>The issue whose conflict fix holds the slot, or <see langword="null"/> when the slot is free.</summary>
    public int? SlotHolder => _rows.Values.FirstOrDefault(r => r.HoldsSlot)?.IssueNumber;

    /// <summary>Builds the queue of <paramref name="repositoryId"/> from its persisted rows.</summary>
    /// <exception cref="ArgumentException">
    /// A row belongs to another repository, two rows track the same issue, or two rows hold the slot.
    /// </exception>
    public static ReviewConflictQueue From(MonitoredRepositoryId repositoryId, IEnumerable<ReviewConflictCheck> rows)
    {
        Dictionary<int, ReviewConflictCheck> byIssue = [];
        foreach (ReviewConflictCheck row in rows)
        {
            if (row.MonitoredRepositoryId != repositoryId)
            {
                throw new ArgumentException(
                    $"Review conflict check of issue #{row.IssueNumber} belongs to repository {row.MonitoredRepositoryId}, not {repositoryId}.",
                    nameof(rows));
            }

            if (!byIssue.TryAdd(row.IssueNumber, row))
            {
                throw new ArgumentException($"Issue #{row.IssueNumber} has more than one review conflict check.", nameof(rows));
            }
        }

        if (byIssue.Values.Count(r => r.HoldsSlot) > 1)
        {
            throw new ArgumentException($"More than one issue holds the review conflict slot of {repositoryId}.", nameof(rows));
        }

        return new ReviewConflictQueue(repositoryId, byIssue);
    }

    /// <summary>
    /// Drops and returns the rows of issues that left the review cycle: merged, closed, failed, untracked or moved to
    /// any state outside it. A holder dropped here frees the slot. <paramref name="reviewCycleIssueNumbers"/> must be
    /// every review-cycle issue of the repository.
    /// </summary>
    public IReadOnlyList<ReviewConflictCheck> Forget(IReadOnlySet<int> reviewCycleIssueNumbers)
    {
        List<ReviewConflictCheck> forgotten = _rows.Values
            .Where(r => !reviewCycleIssueNumbers.Contains(r.IssueNumber))
            .ToList();
        foreach (ReviewConflictCheck row in forgotten)
        {
            _rows.Remove(row.IssueNumber);
        }

        return forgotten;
    }

    /// <summary>
    /// The next step for the pull requests in <paramref name="reviewIssues"/> against <paramref name="defaultHeadSha"/>,
    /// oldest-first by review entry. A pull request whose pair was already checked is not checked again; one whose
    /// unchanged pair recorded a conflict while the slot was held takes the free slot now (<see cref="ReviewConflictStep.Fix"/>).
    /// The first pull request whose pair is unchecked is checked next. An issue with no verified head is skipped.
    /// </summary>
    public ReviewConflictStep Advance(IEnumerable<ReviewIssueInfo> reviewIssues, string defaultHeadSha)
    {
        foreach (ReviewIssueInfo issue in InCheckOrder(reviewIssues))
        {
            ReviewConflictPair pair = ReviewConflictPair.Of(issue.VerifiedHeadSha!, defaultHeadSha);
            if (!_rows.TryGetValue(issue.IssueNumber, out ReviewConflictCheck? row) || !row.IsFor(pair))
            {
                return new ReviewConflictStep.Check(issue, pair);
            }

            if (row is { Outcome: ReviewConflictOutcome.Conflict, HoldsSlot: false } && CanTakeSlot(issue, pair))
            {
                row.TakeSlot();
                return new ReviewConflictStep.Fix(issue, pair);
            }
        }

        return new ReviewConflictStep.Idle();
    }

    /// <summary>
    /// Records what the check of <paramref name="pair"/> found for <paramref name="issue"/>. A conflict takes the slot
    /// when the slot is free or already the issue's own, the issue has conflict-fix attempts left, the checked head is
    /// still its verified head, and no pull request that entered review before it waits with a conflict that could
    /// take the slot itself (<see cref="Advance"/> sends that one first); otherwise the conflict waits. A clean or
    /// up-to-date result leaves a held slot held. <paramref name="reviewIssues"/> must be every pull request of the
    /// repository waiting in review.
    /// </summary>
    public RecordedCheck Record(
        IReadOnlyList<ReviewIssueInfo> reviewIssues,
        ReviewIssueInfo issue,
        ReviewConflictPair pair,
        ReviewConflictOutcome outcome,
        DateTimeOffset checkedAt)
    {
        bool isNew = !_rows.TryGetValue(issue.IssueNumber, out ReviewConflictCheck? row);
        if (row is null)
        {
            row = ReviewConflictCheck.Create(RepositoryId, issue.IssueNumber, pair, outcome, checkedAt);
            _rows[issue.IssueNumber] = row;
        }
        else
        {
            row.Record(pair, outcome, checkedAt);
        }

        bool tookSlot = outcome is ReviewConflictOutcome.Conflict
            && CanTakeSlot(issue, pair)
            && !HasOlderWaitingConflict(reviewIssues, issue, pair.DefaultHeadSha);
        if (tookSlot)
        {
            row.TakeSlot();
        }

        return new RecordedCheck(row, isNew, tookSlot);
    }

    /// <summary>
    /// The slot holder whose fix the conflict of <paramref name="issueNumber"/> waits for: its last check of
    /// <paramref name="pullRequestHeadSha"/> found a conflict and another issue holds the slot. Otherwise
    /// <see langword="null"/>.
    /// </summary>
    public int? WaitsFor(int issueNumber, string? pullRequestHeadSha) =>
        _rows.TryGetValue(issueNumber, out ReviewConflictCheck? row)
        && row is { Outcome: ReviewConflictOutcome.Conflict, HoldsSlot: false }
        && string.Equals(row.CheckedPullRequestHeadSha, pullRequestHeadSha, StringComparison.Ordinal)
            ? SlotHolder
            : null;

    /// <summary>What each row shows on the board: whether it holds the slot, and the holder it waits for.</summary>
    public IReadOnlyDictionary<int, ConflictWait> Waits() =>
        _rows.ToDictionary(r => r.Key, r => new ConflictWait(r.Value.HoldsSlot, WaitsFor(r.Key, r.Value.CheckedPullRequestHeadSha)));

    private bool CanTakeSlot(ReviewIssueInfo issue, ReviewConflictPair pair) =>
        (SlotHolder is null || SlotHolder == issue.IssueNumber)
        && issue.RebaseConflictAttempts < issue.RebaseConflictAttemptLimit
        && string.Equals(issue.VerifiedHeadSha, pair.PullRequestHeadSha, StringComparison.Ordinal);

    private bool HasOlderWaitingConflict(
        IReadOnlyList<ReviewIssueInfo> reviewIssues,
        ReviewIssueInfo issue,
        string defaultHeadSha) =>
        InCheckOrder(reviewIssues)
            .TakeWhile(i => i.IssueNumber != issue.IssueNumber)
            .Any(older =>
            {
                ReviewConflictPair olderPair = ReviewConflictPair.Of(older.VerifiedHeadSha!, defaultHeadSha);
                return _rows.TryGetValue(older.IssueNumber, out ReviewConflictCheck? row)
                    && row is { Outcome: ReviewConflictOutcome.Conflict, HoldsSlot: false }
                    && row.IsFor(olderPair)
                    && CanTakeSlot(older, olderPair);
            });

    private static IEnumerable<ReviewIssueInfo> InCheckOrder(IEnumerable<ReviewIssueInfo> reviewIssues) =>
        reviewIssues
            .Where(i => !string.IsNullOrWhiteSpace(i.VerifiedHeadSha))
            .OrderBy(i => i.EnteredReviewAt)
            .ThenBy(i => i.IssueNumber);
}

/// <summary>What <see cref="ReviewConflictQueue.Advance"/> asks the review conflict check to do next.</summary>
internal abstract record ReviewConflictStep
{
    private ReviewConflictStep()
    {
    }

    /// <summary>Every pair is checked and no waiting conflict can take the slot.</summary>
    public sealed record Idle : ReviewConflictStep;

    /// <summary>Check <paramref name="Pair"/> of <paramref name="Issue"/>'s pull request.</summary>
    public sealed record Check(ReviewIssueInfo Issue, ReviewConflictPair Pair) : ReviewConflictStep;

    /// <summary>A waiting conflict took the free slot: send <paramref name="Issue"/> to its conflict fix.</summary>
    public sealed record Fix(ReviewIssueInfo Issue, ReviewConflictPair Pair) : ReviewConflictStep;
}

/// <summary>
/// The row <see cref="ReviewConflictQueue.Record"/> wrote, whether it is new, and whether its conflict took the slot,
/// so the issue is sent to its conflict fix.
/// </summary>
internal sealed record RecordedCheck(ReviewConflictCheck Row, bool IsNew, bool TookSlot);

/// <summary>A row's board view: whether it holds the slot, and the holder its conflict waits for.</summary>
internal sealed record ConflictWait(bool HoldsSlot, int? WaitsFor);
