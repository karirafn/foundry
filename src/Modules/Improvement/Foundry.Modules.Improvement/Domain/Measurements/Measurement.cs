using Foundry.Modules.Improvement.Domain.Intake;
using Foundry.Shared;

namespace Foundry.Modules.Improvement.Domain.Measurements;

/// <summary>
/// A merged suggestion's before-and-after comparison. The after-window is [<see cref="AfterFrom"/>,
/// <see cref="AfterTo"/>); the before-window has the same length and ends where it starts. Both bounds are
/// <see langword="null"/> when no window ever started, which is insufficient data.
/// </summary>
internal sealed record Measurement
{
    private Measurement(DateTimeOffset? afterFrom, DateTimeOffset? afterTo, IReadOnlyList<MeasuredEntry> entries)
    {
        AfterFrom = afterFrom;
        AfterTo = afterTo;
        Entries = entries;
    }

    public DateTimeOffset? AfterFrom { get; }

    public DateTimeOffset? AfterTo { get; }

    public IReadOnlyList<MeasuredEntry> Entries { get; }

    /// <summary>
    /// Helped when every deciding entry improved, no improvement when any did not, and insufficient data when none
    /// decides: a comparison over too few runs is no evidence either way.
    /// </summary>
    public MeasurementOutcome Outcome
    {
        get
        {
            List<MeasuredEntry> deciding = [.. Entries.Where(e => e.Decides)];

            if (deciding.Count == 0)
            {
                return MeasurementOutcome.InsufficientData;
            }

            return deciding.TrueForAll(e => e.Improved) ? MeasurementOutcome.Helped : MeasurementOutcome.NoImprovement;
        }
    }

    /// <summary>The comparison over the after-window [<paramref name="afterFrom"/>, <paramref name="afterTo"/>).</summary>
    /// <exception cref="ArgumentException">The window does not end after it starts.</exception>
    public static Measurement Over(DateTimeOffset afterFrom, DateTimeOffset afterTo, IReadOnlyList<MeasuredEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        if (afterTo <= afterFrom)
        {
            throw new ArgumentException("An after-window must end after it starts.", nameof(afterTo));
        }

        return new Measurement(afterFrom, afterTo, entries);
    }

    /// <summary>No run carried the change within <see cref="ImprovementThresholds.MeasurementWindow"/> of its merge.</summary>
    public static Measurement WithoutWindow { get; } = new(null, null, []);

    /// <summary>
    /// When an after-window that started at <paramref name="start"/> ends, judged at <paramref name="now"/> from the
    /// candidate entries' after-window figures so far: once every candidate counted
    /// <see cref="ImprovementThresholds.MeasurementRunTarget"/> in its denominator, or at
    /// <see cref="ImprovementThresholds.MeasurementWindow"/> after the start, whichever comes first. A candidate is a
    /// cited rate with a declared direction; with none, only the time limit applies. <see langword="null"/> while it runs on.
    /// </summary>
    public static DateTimeOffset? EndOf(DateTimeOffset start, DateTimeOffset now, IReadOnlyList<WindowFigure> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);

        DateTimeOffset limit = start + ImprovementThresholds.MeasurementWindow;

        if (now >= limit)
        {
            return limit;
        }

        bool targetReached = candidates.Count > 0
            && candidates.All(f => f.Denominator >= ImprovementThresholds.MeasurementRunTarget);

        return targetReached && now > start ? now : null;
    }

    /// <summary>Whether <paramref name="figure"/> could decide the outcome: a rate with a declared direction.</summary>
    public static bool IsCandidate(WindowFigure figure) =>
        figure.Direction != MetricDirection.None && figure.Denominator is not null;
}
