namespace Foundry.Modules.Workers.Contracts.Queries;

/// <summary>One stretch Foundry was not running, from one Host Session's last heartbeat to the next session's start.</summary>
public sealed record DowntimeInterval(DateTimeOffset StartedAt, DateTimeOffset EndedAt);
