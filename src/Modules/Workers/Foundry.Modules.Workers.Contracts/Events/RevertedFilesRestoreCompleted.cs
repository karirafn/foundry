using Foundry.Modules.Monitoring.Contracts;
using Foundry.Shared;

namespace Foundry.Modules.Workers.Contracts.Events;

/// <summary>
/// The Publisher's restore mode finished the pending restore of issue <paramref name="IssueNumber"/> with
/// <paramref name="Outcome"/>. A pushed restore needs no handler: the pull request's head moved, and the head-moved
/// path takes the issue on (ADR 0113).
/// </summary>
public sealed record RevertedFilesRestoreCompleted(
    MonitoredRepositoryId RepositoryId,
    int IssueNumber,
    RevertedFilesRestoreOutcome Outcome) : IIntegrationEvent;
