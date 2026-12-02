using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;

namespace Foundry.Modules.Issues.Contracts;

/// <summary>
/// What a run for a finished issue needs to start without claiming it: the issue, its repository, and the facts its
/// postmortem reads. <paramref name="Transitions"/> is the issue's step transition log in the order it was written.
/// <paramref name="PullRequestUrl"/> is the pull request it completed with; <see langword="null"/> when it has none.
/// </summary>
public sealed record FinishedIssueDispatch(
    IssueId IssueId,
    int IssueNumber,
    string Title,
    string RepositorySlug,
    Uri CloneUrl,
    MonitoredRepositoryId MonitoredRepositoryId,
    WorkerProvider Provider,
    string IssueApiUrl,
    IReadOnlyList<IssueTransitionFact> Transitions,
    IReadOnlyList<Clarification> Clarifications,
    bool DemandEscalated,
    string? PullRequestUrl = null);

/// <summary>One row of an issue's step transition log: the state entered, why, in which round, by which run and actor.</summary>
public sealed record IssueTransitionFact(
    string State,
    string? Cause,
    int Round,
    Guid? WorkerRunId,
    string? Actor,
    DateTimeOffset EnteredAt);
