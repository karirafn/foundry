using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;

namespace Foundry.Modules.Issues.Domain.ValueObjects;

/// <summary>
/// Ordering key for dispatch candidates in dispatch priority order (ADR 0141).
/// Lower key = dispatched first. Started work comes first, earliest <see cref="StartedAt"/> first; every unstarted
/// candidate (null <see cref="StartedAt"/>) follows. Ties compare by TierRank, then Position, then IssueNumber, then Id.
/// Within the same repository and tier the lowest issue number is dispatched first (ADR 0025);
/// Id only breaks ties between repositories that share a position.
/// </summary>
public readonly record struct DispatchOrderKey(
    DateTimeOffset? StartedAt,
    int TierRank,
    int Position,
    int IssueNumber,
    IssueId Id) : IComparable<DispatchOrderKey>, IComparable
{
    /// <summary>
    /// Builds a <see cref="DispatchOrderKey"/> from a queued issue and its repository position.
    /// Position is external to the aggregate — it comes from the repository's EligibleRepository.Position.
    /// </summary>
    public static DispatchOrderKey For(QueuedIssue issue, int position) =>
        new(issue.StartedAt, issue.TierRank, position, issue.IssueNumber, issue.Id);

    /// <summary>
    /// Ranks after every queued-issue tier, so a post-mortem started at the same moment as an issue yields to it.
    /// </summary>
    public const int PostmortemTierRank = 5;

    /// <summary>
    /// Builds the key of a waiting post-mortem for <paramref name="finishedIssue"/>. It is started work: it ranks by the
    /// issue's <see cref="Issue.StartedAt"/>, or by <paramref name="requestedAt"/> for an issue that finished without a
    /// recorded start.
    /// </summary>
    public static DispatchOrderKey ForPostmortem(Issue finishedIssue, DateTimeOffset requestedAt, int position) =>
        new(finishedIssue.StartedAt ?? requestedAt, PostmortemTierRank, position, finishedIssue.IssueNumber, finishedIssue.Id);

    public static bool operator <(DispatchOrderKey left, DispatchOrderKey right) => left.CompareTo(right) < 0;

    public static bool operator >(DispatchOrderKey left, DispatchOrderKey right) => left.CompareTo(right) > 0;

    public static bool operator <=(DispatchOrderKey left, DispatchOrderKey right) => left.CompareTo(right) <= 0;

    public static bool operator >=(DispatchOrderKey left, DispatchOrderKey right) => left.CompareTo(right) >= 0;

    public int CompareTo(DispatchOrderKey other)
    {
        int startedComparison = CompareStarted(StartedAt, other.StartedAt);
        if (startedComparison != 0)
        {
            return startedComparison;
        }

        int tierComparison = TierRank.CompareTo(other.TierRank);
        if (tierComparison != 0)
        {
            return tierComparison;
        }

        int positionComparison = Position.CompareTo(other.Position);
        if (positionComparison != 0)
        {
            return positionComparison;
        }

        int issueNumberComparison = IssueNumber.CompareTo(other.IssueNumber);
        if (issueNumberComparison != 0)
        {
            return issueNumberComparison;
        }

        return Id.CompareTo(other.Id);
    }

    // Started before unstarted, then earlier start first.
    private static int CompareStarted(DateTimeOffset? left, DateTimeOffset? right) => (left, right) switch
    {
        ({ } l, { } r) => l.CompareTo(r),
        (not null, null) => -1,
        (null, not null) => 1,
        _ => 0,
    };

    int IComparable.CompareTo(object? obj)
    {
        if (obj is not DispatchOrderKey other)
        {
            throw new ArgumentException($"Object must be of type {nameof(DispatchOrderKey)}.", nameof(obj));
        }

        return CompareTo(other);
    }
}
