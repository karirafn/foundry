namespace Foundry.Modules.Workers.Contracts.Queries;

/// <summary>
/// The pause intervals that overlap a window. A pause that started before <paramref name="IntervalsRecordedSince"/>
/// has no interval, so time before it is unknown rather than unpaused.
/// </summary>
public sealed record DispatchPauseHistory(
    DateTimeOffset IntervalsRecordedSince,
    IReadOnlyList<PauseInterval> Intervals);
