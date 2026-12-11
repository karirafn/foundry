namespace Foundry.Modules.Issues.Contracts;

/// <summary>
/// The times an issue's flow figures are measured between: its detection, its start (its first worker run claim of
/// any kind, <see langword="null"/> until then), and its completion when it is completed now.
/// <paramref name="DetectedBeforeTransitionLog"/> says it was detected before the step transition log began, so its
/// start may be its detection time standing in for a claim made before the log.
/// </summary>
public sealed record IssueFlowFacts(
    IssueId IssueId,
    DateTimeOffset DetectedAt,
    DateTimeOffset? StartedAt,
    IssueCompletion? Completion,
    bool DetectedBeforeTransitionLog);

/// <summary>When a completed issue completed, and whether its pull request merged (otherwise it was closed).</summary>
public sealed record IssueCompletion(DateTimeOffset CompletedAt, bool PullRequestMerged);
