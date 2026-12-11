namespace Foundry.Modules.Workers.Contracts.Queries;

/// <summary>
/// The stretches Foundry was not running within a window. Time before <paramref name="SessionsRecordedSince"/>, the
/// first recorded Host Session's start, is unknown rather than running or down; it is
/// <see cref="DateTimeOffset.MaxValue"/> while no session has been recorded.
/// </summary>
public sealed record DowntimeHistory(
    DateTimeOffset SessionsRecordedSince,
    IReadOnlyList<DowntimeInterval> Intervals);
