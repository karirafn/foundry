using Foundry.Modules.Monitoring.Contracts;

namespace Foundry.Modules.Issues.Contracts;

/// <summary>
/// One stretch an issue sat ready for dispatch: consecutive transition rows in a ready state (<c>queued</c>,
/// <c>continuation_queued</c>, <c>revision_queued</c>, <c>triage_queued</c> or <c>review_queued</c>) from
/// <see cref="StartedAt"/>, the first row's entry, to <see cref="ClaimedAt"/>, the entry of the claim row that ended it.
/// </summary>
public sealed record ReadyStay(
    IssueId IssueId,
    MonitoredRepositoryId MonitoredRepositoryId,
    ReadyQueue Queue,
    DateTimeOffset StartedAt,
    DateTimeOffset ClaimedAt);
