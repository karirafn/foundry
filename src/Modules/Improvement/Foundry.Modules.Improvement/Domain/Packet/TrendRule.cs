using Foundry.Shared;

namespace Foundry.Modules.Improvement.Domain.Packet;

/// <summary>
/// Marks a figure's latest finished week against the weeks before it, so the audit reviews a figure that just got worse
/// before one that has always had its value. The constants are reasoned, not fitted to history (ADR 0094: code owns
/// the arithmetic, Claude judges the cause).
/// </summary>
internal static class TrendRule
{
    /// <summary>The most finished weeks before the latest one that form the baseline.</summary>
    public const int WindowWeeks = 8;

    /// <summary>The fewest earlier weeks a baseline needs, so a figure with little history is never marked.</summary>
    public const int MinimumHistory = 4;

    /// <summary>How many median absolute deviations a change must exceed, so a noisy figure's wobble stays steady.</summary>
    public const decimal SpreadMultiplier = 2m;

    /// <summary>The share of the median a change must exceed, so a constant figure's 1% wobble stays steady.</summary>
    public const decimal RelativeFloor = 0.10m;

    /// <summary>The fewest samples a share or percentile needs, so a figure over a handful of samples is never marked.</summary>
    public const decimal MinimumDenominator = 5m;

    /// <summary>
    /// The trend of <paramref name="value"/> against <paramref name="baseline"/>, or <see langword="null"/> when the
    /// figure has no direction, its <paramref name="denominator"/> is under <see cref="MinimumDenominator"/>, or the
    /// baseline is shorter than <see cref="MinimumHistory"/>. A change beyond the median by more than
    /// <c>max(SpreadMultiplier × MAD, RelativeFloor × |median|)</c> is worse or better by the figure's direction.
    /// </summary>
    public static MetricTrend? Of(
        IReadOnlyCollection<decimal> baseline,
        decimal value,
        decimal? denominator,
        MetricDirection direction)
    {
        if (direction == MetricDirection.None
            || denominator < MinimumDenominator
            || baseline.Count < MinimumHistory)
        {
            return null;
        }

        decimal median = Median(baseline);
        decimal mad = Median([.. baseline.Select(x => Math.Abs(x - median))]);
        decimal threshold = Math.Max(SpreadMultiplier * mad, RelativeFloor * Math.Abs(median));
        decimal worsening = direction == MetricDirection.LowerIsBetter ? value - median : median - value;

        TrendMark mark = worsening > threshold ? TrendMark.Worse
            : -worsening > threshold ? TrendMark.Better
            : TrendMark.Steady;

        return new MetricTrend(median, value, mark);
    }

    private static decimal Median(IReadOnlyCollection<decimal> values)
    {
        decimal[] sorted = [.. values.Order()];
        int middle = sorted.Length / 2;

        return sorted.Length % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2m;
    }
}
