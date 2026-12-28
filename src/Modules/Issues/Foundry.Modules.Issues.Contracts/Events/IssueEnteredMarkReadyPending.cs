using Foundry.Modules.Monitoring.Contracts;
using Foundry.Shared;

namespace Foundry.Modules.Issues.Contracts.Events;

/// <summary>
/// Raised when an issue enters the mark-ready-pending state (ADR 0120). Monitoring nudges its mark-ready step from
/// it, so the pull request is marked ready straight away rather than on the next scheduled poll.
/// </summary>
public sealed record IssueEnteredMarkReadyPending(
    MonitoredRepositoryId RepositoryId,
    int IssueNumber) : IIntegrationEvent;
