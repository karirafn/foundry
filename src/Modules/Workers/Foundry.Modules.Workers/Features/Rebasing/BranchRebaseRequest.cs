using Foundry.Modules.Monitoring.Contracts;
using Foundry.Shared;

namespace Foundry.Modules.Workers.Features.Rebasing;

/// <summary>One <c>RebasePending</c> episode of an issue, the key a repeated request is recognised by.</summary>
internal readonly record struct RebaseEpisode(
    MonitoredRepositoryId RepositoryId,
    int IssueNumber,
    DateTimeOffset EnteredRebasePendingAt);

/// <summary>A queued request to rebase <paramref name="Branch"/> for <paramref name="Episode"/>.</summary>
internal sealed record BranchRebaseRequest(RebaseEpisode Episode, BranchName Branch);
