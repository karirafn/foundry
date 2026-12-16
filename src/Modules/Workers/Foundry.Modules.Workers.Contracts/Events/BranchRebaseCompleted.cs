using Foundry.Modules.Monitoring.Contracts;
using Foundry.Shared;

namespace Foundry.Modules.Workers.Contracts.Events;

/// <summary>
/// The Branch Rebaser finished one request for issue <paramref name="IssueNumber"/> with <paramref name="Outcome"/>.
/// A rebase request leaves <paramref name="CheckKey"/> <see langword="null"/> and carries the <c>RebasePending</c>
/// episode it was for in <paramref name="EnteredRebasePendingAt"/>. A conflict check, which pushes nothing, carries
/// the <paramref name="CheckKey"/> its caller sent, and <paramref name="EnteredRebasePendingAt"/> is then
/// <see langword="default"/> and meaningless.
/// </summary>
public sealed record BranchRebaseCompleted(
    MonitoredRepositoryId RepositoryId,
    int IssueNumber,
    DateTimeOffset EnteredRebasePendingAt,
    BranchRebaseOutcome Outcome,
    string? CheckKey = null) : IIntegrationEvent;
