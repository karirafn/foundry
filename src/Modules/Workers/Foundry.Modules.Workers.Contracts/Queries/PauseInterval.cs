namespace Foundry.Modules.Workers.Contracts.Queries;

/// <summary>
/// One stretch a pause reason held dispatch. <paramref name="Host"/> is the paused provider host, set only for
/// <see cref="PauseIntervalReason.Host"/>; <paramref name="EndedAt"/> is <see langword="null"/> while the pause still holds.
/// </summary>
public sealed record PauseInterval(
    PauseIntervalReason Reason,
    string? Host,
    DateTimeOffset StartedAt,
    DateTimeOffset? EndedAt);
