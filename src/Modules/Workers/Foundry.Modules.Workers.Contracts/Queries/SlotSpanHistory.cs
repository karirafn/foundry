namespace Foundry.Modules.Workers.Contracts.Queries;

/// <summary>
/// The slot spans that overlap a window, newest container stop first, and how many runs that completed or failed in the
/// window recorded no container stop, so their span is unknown.
/// </summary>
public sealed record SlotSpanHistory(IReadOnlyList<SlotSpan> Spans, int MissingExitCount);
