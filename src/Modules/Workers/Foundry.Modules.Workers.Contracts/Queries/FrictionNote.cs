using Foundry.Modules.Monitoring.Contracts;

namespace Foundry.Modules.Workers.Contracts.Queries;

/// <summary>
/// One friction item a terminal run reported in its verdict. <paramref name="Category"/> is the token that keys its
/// <c>workers.friction</c> figure. <paramref name="Note"/> is untrusted model text. <paramref name="EndedAt"/> is when the
/// run completed or failed.
/// </summary>
public sealed record FrictionNote(
    WorkerRunId RunId,
    string Role,
    Guid? IssueId,
    MonitoredRepositoryId? RepositoryId,
    string Category,
    string Note,
    DateTimeOffset EndedAt);
