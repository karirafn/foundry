using Foundry.Modules.Monitoring.Contracts;

namespace Foundry.Modules.Monitoring.Features.ReviewConflict;

/// <summary>
/// The last review conflict check of one pull request waiting in review, keyed by repository and issue number: the
/// (pull request head, default head) pair it judged and what it found. A pair already judged is not checked again.
/// <see cref="HoldsSlot"/> marks the one issue per repository whose conflict fix is in flight; it keeps the slot until
/// its issue leaves review and the states a fix passes through on its way back (<see cref="ReviewConflictQueue"/>).
/// </summary>
public sealed class ReviewConflictCheck
{
    // Private parameterless constructor for EF Core materialization.
    private ReviewConflictCheck()
    {
    }

    public MonitoredRepositoryId MonitoredRepositoryId { get; private set; }

    public int IssueNumber { get; private set; }

    public string CheckedPullRequestHeadSha { get; private set; } = string.Empty;

    public string CheckedDefaultHeadSha { get; private set; } = string.Empty;

    public ReviewConflictOutcome Outcome { get; private set; }

    public bool HoldsSlot { get; private set; }

    public DateTimeOffset CheckedAt { get; private set; }

    internal ReviewConflictPair CheckedPair => ReviewConflictPair.Of(CheckedPullRequestHeadSha, CheckedDefaultHeadSha);

    internal static ReviewConflictCheck Create(
        MonitoredRepositoryId repositoryId,
        int issueNumber,
        ReviewConflictPair pair,
        ReviewConflictOutcome outcome,
        DateTimeOffset checkedAt)
    {
        ReviewConflictCheck check = new()
        {
            MonitoredRepositoryId = repositoryId,
            IssueNumber = issueNumber,
        };
        check.Record(pair, outcome, checkedAt);
        return check;
    }

    internal bool IsFor(ReviewConflictPair pair) => CheckedPair == pair;

    /// <summary>Records what a check of <paramref name="pair"/> found. A slot already held stays held.</summary>
    internal void Record(ReviewConflictPair pair, ReviewConflictOutcome outcome, DateTimeOffset checkedAt)
    {
        CheckedPullRequestHeadSha = pair.PullRequestHeadSha;
        CheckedDefaultHeadSha = pair.DefaultHeadSha;
        Outcome = outcome;
        CheckedAt = checkedAt;
    }

    /// <exception cref="InvalidOperationException">The last check found no conflict.</exception>
    internal void TakeSlot()
    {
        if (Outcome is not ReviewConflictOutcome.Conflict)
        {
            throw new InvalidOperationException(
                $"Review conflict check of issue #{IssueNumber} found no conflict, so it cannot take the slot.");
        }

        HoldsSlot = true;
    }
}
