using Foundry.Shared;

namespace Foundry.Modules.Monitoring.Contracts;

/// <summary>
/// Raised by Monitoring's mark-ready step once it resolved a mark-ready-pending issue (ADR 0120).
/// <see cref="Marked"/> is true when the pull request reads non-draft, and false when the step failed open after its
/// bounded retries, leaving the pull request a draft.
/// </summary>
public sealed record MarkReadyResolved(
    MonitoredRepositoryId RepositoryId,
    int IssueNumber,
    bool Marked) : IIntegrationEvent;
