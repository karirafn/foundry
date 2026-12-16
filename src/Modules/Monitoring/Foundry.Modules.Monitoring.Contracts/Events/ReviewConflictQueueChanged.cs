using Foundry.Shared;

namespace Foundry.Modules.Monitoring.Contracts;

/// <summary>
/// The review conflict check changed which issue holds the repository's conflict-fix slot, or which issues wait for
/// it, for <paramref name="IssueNumbers"/> without changing their state. Ephemeral: delivered directly via
/// <c>IIntegrationEventProcessor</c>, never through the outbox — a lost one only leaves an open issue pane stale until
/// the next change.
/// </summary>
/// <param name="RepositoryId">The monitored repository whose slot or waiting issues changed.</param>
/// <param name="IssueNumbers">The issues whose conflict wait changed, in ascending order.</param>
public sealed record ReviewConflictQueueChanged(
    MonitoredRepositoryId RepositoryId,
    IReadOnlyList<int> IssueNumbers) : IIntegrationEvent;
