using Foundry.Shared;

namespace Foundry.Modules.Monitoring.Features.PullRequestWatch;

/// <summary>
/// The one outcome a <see cref="PullRequestWatch"/> read reaches for an issue that holds a pull request. A failed
/// read is a <c>Result</c> failure instead.
/// </summary>
internal abstract record PullRequestWayOut
{
    private PullRequestWayOut()
    {
    }

    /// <summary>The issue was closed, and whether its pull request had merged by then.</summary>
    public sealed record IssueClosed(bool PullRequestMerged) : PullRequestWayOut;

    /// <summary>The pull request was closed without being merged.</summary>
    public sealed record PullRequestClosed : PullRequestWayOut;

    public sealed record Merged : PullRequestWayOut;

    public sealed record Open(CommitSha Head, bool IsDraft) : PullRequestWayOut;
}
