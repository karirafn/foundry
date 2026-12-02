using Foundry.Modules.Improvement.Domain.Packet;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Shared;

namespace Foundry.Modules.Improvement.Domain.Measurements;

/// <summary>One cited entry recomputed over one window: its value over its denominator, and which way it improves.</summary>
internal sealed record WindowFigure(decimal? Value, decimal? Denominator, MetricDirection Direction)
{
    /// <summary>The value as a share of the denominator; <see langword="null"/> when either is unknown or nothing was counted.</summary>
    public decimal? Rate => Value is { } value && Denominator is { } denominator && denominator > 0 ? value / denominator : null;

    /// <summary>
    /// The entry <paramref name="entryId"/> in a recomputed window. A grouped row with nothing to count in the window is
    /// absent from it; it then counts 0 over the denominator its siblings (the entries sharing its
    /// <see cref="ImprovementMetricIds.ListPrefix"/>) share, or over 0 when it has none, so it cannot decide.
    /// </summary>
    public static WindowFigure Of(MetricEntryId entryId, IReadOnlyList<MetricEntry> window)
    {
        if (window.FirstOrDefault(e => e.Id == entryId) is { } entry)
        {
            return new WindowFigure(entry.Value, entry.Denominator, entry.Direction);
        }

        string prefix = ImprovementMetricIds.ListPrefix(entryId);
        MetricEntry? sibling = window.FirstOrDefault(e =>
            e.Denominator is not null && !e.NoData && ImprovementMetricIds.ListPrefix(e.Id) == prefix);

        return sibling is null
            ? new WindowFigure(0m, 0m, MetricDirection.None)
            : new WindowFigure(0m, sibling.Denominator, sibling.Direction);
    }
}
