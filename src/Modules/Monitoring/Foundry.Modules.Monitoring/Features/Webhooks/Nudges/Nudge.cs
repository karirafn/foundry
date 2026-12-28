using Foundry.Modules.Monitoring.Contracts;

namespace Foundry.Modules.Monitoring.Features.Webhooks.Nudges;

/// <summary>The poll pass a <see cref="Nudge"/> asks <see cref="Polling.RepositoryPoller"/> to run.</summary>
internal enum NudgePass
{
    /// <summary>Issue listing: detection, detail change and complete-listing untrack.</summary>
    IssueListing,

    /// <summary>Issue listing followed by the dependency pass on the same provider instance.</summary>
    IssueListingAndDependencies,

    /// <summary>Dependency pass alone (follow-up after a nudged listing detected new issues).</summary>
    Dependencies,

    /// <summary>Review pass for one issue.</summary>
    Review,

    /// <summary>Checks pass for one issue.</summary>
    Checks,

    /// <summary>The branch-rules eligibility step.</summary>
    BranchRules,

    /// <summary>The post-run rebase step for one issue (ADR 0087).</summary>
    Rebase,

    /// <summary>The merge step for one issue: merge its pull request after its checks passed (ADR 0105).</summary>
    Merge,

    /// <summary>The mark-ready step for one issue: mark its draft pull request ready before review (ADR 0120).</summary>
    MarkReady,

    /// <summary>The awaiting-input step for one issue: post its questions, or read replies (ADR 0096).</summary>
    AwaitingInput,

    /// <summary>The failed-triage edit step for one issue: an edit sends a failed triage back to triage (issue #773).</summary>
    TriageFailedEdit,

    /// <summary>The spec-rewrite step for one issue: a rewritten spec sends the issue back to triage (ADR 0125).</summary>
    SpecRewrite,

    /// <summary>
    /// The review conflict check for a whole repository: checks its pull requests waiting in review for a conflict
    /// with the default branch, and sends the first conflicting one to a fix.
    /// </summary>
    ReviewConflict,
}

/// <summary>
/// Identifies one nudgeable pass: <c>(repository, pass, issue?)</c>. Nudges with the same key
/// coalesce and share one rate cap (ADR 0085).
/// </summary>
internal readonly record struct NudgeKey(MonitoredRepositoryId RepositoryId, NudgePass Pass, int? IssueNumber = null);

/// <summary>
/// A request to run one poll pass now, or not before <see cref="NotBefore"/> (deadline nudges).
/// A nudge never changes domain state itself — it only runs an existing <see cref="Polling.RepositoryPoller"/> pass.
/// </summary>
internal readonly record struct Nudge(NudgeKey Key, DateTimeOffset? NotBefore = null);
