using Foundry.Modules.Monitoring.Contracts;
using Foundry.Shared;

namespace Foundry.Modules.Workers.Contracts.Events;

/// <summary>
/// The Branch Rebaser finished one rebase request: <paramref name="Outcome"/> for the <c>RebasePending</c> episode that
/// issue <paramref name="IssueNumber"/> entered at <paramref name="EnteredRebasePendingAt"/>, the episode key the
/// request carried.
/// </summary>
public sealed record BranchRebaseCompleted(
    MonitoredRepositoryId RepositoryId,
    int IssueNumber,
    DateTimeOffset EnteredRebasePendingAt,
    BranchRebaseOutcome Outcome) : IIntegrationEvent;
