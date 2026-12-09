using Foundry.Modules.Monitoring.Contracts;

namespace Foundry.Modules.Issues.Contracts;

/// <summary>
/// An issue that completed with its pull request merged, in its repository (kept after the repository is removed), when
/// it completed, and its effective kind: the kind label's, else the kind triage judged (ADR 0097), as one of
/// <c>bug</c>, <c>feature</c>, <c>refactor</c> or <c>documentation</c>, or null when neither decided it.
/// </summary>
public sealed record MergedIssue(
    IssueId IssueId,
    MonitoredRepositoryId MonitoredRepositoryId,
    DateTimeOffset CompletedAt,
    string? Kind)
{
    /// <summary>The <see cref="Kind"/> of an issue that fixes a bug.</summary>
    public const string BugKind = "bug";

    public bool IsBugFix => Kind == BugKind;
}
