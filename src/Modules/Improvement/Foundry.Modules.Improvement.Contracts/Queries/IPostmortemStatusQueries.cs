namespace Foundry.Modules.Improvement.Contracts.Queries;

public interface IPostmortemStatusQueries
{
    /// <summary>
    /// The latest postmortem record of each of <paramref name="issueIds"/>, the one with the latest finish time, read in
    /// one query. An issue with no record has no key.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, PostmortemStatusInfo>> GetLatestPostmortemStatusesAsync(
        IReadOnlyCollection<Guid> issueIds,
        CancellationToken cancellationToken);
}

/// <summary>
/// One postmortem record's status. <paramref name="Status"/> is one of <see cref="PostmortemStatusTokens"/>;
/// <paramref name="SkippedReason"/> (one of <see cref="PostmortemSkippedReasonTokens"/>) is set only when skipped, and
/// <paramref name="FailureCategory"/> only when failed. <paramref name="FinishedAt"/> is when the issue entered the
/// terminal state the record is for.
/// </summary>
public sealed record PostmortemStatusInfo(
    string Status,
    string? SkippedReason,
    string? FailureCategory,
    DateTimeOffset FinishedAt);

/// <summary>The wire tokens of a postmortem record's status.</summary>
public static class PostmortemStatusTokens
{
    public const string Skipped = "skipped";
    public const string Requested = "requested";
    public const string Claimed = "claimed";
    public const string Running = "running";
    public const string Completed = "completed";
    public const string Failed = "failed";
}

/// <summary>The wire tokens of why a finished issue got no postmortem.</summary>
public static class PostmortemSkippedReasonTokens
{
    /// <summary>The issue's runs showed no friction that needs judgment.</summary>
    public const string NoFriction = "no_friction";

    /// <summary>The Self-improvement switch was off when the issue finished.</summary>
    public const string SwitchedOff = "switched_off";

    /// <summary>The issue or its repository stopped being tracked before the postmortem ran.</summary>
    public const string IssueRemoved = "issue_removed";

    /// <summary>The issue finished before postmortems were recorded.</summary>
    public const string Untracked = "untracked";
}
