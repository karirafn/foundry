namespace Foundry.Modules.Issues.Domain.ValueObjects;

/// <summary>
/// One position on an issue's lifecycle path, in path order: the queue waits come before Triage, Implement, Review and
/// Post-mortem. The steps after <see cref="Done"/> follow the issue's terminal state, and the Improvement module's
/// postmortem record decides their status.
/// </summary>
public enum IssueLifecycleStep
{
    Detected,
    TriageQueued,
    Triage,
    Queued,
    Implement,
    Publish,
    Rebase,
    Checks,
    ReviewQueued,
    Review,
    MarkReady,
    YourReview,
    Merge,
    Done,
    PostmortemQueued,
    Postmortem,
}
