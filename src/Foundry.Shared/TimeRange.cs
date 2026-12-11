namespace Foundry.Shared;

/// <summary>A stretch of time from <see cref="Start"/> to <see cref="End"/>, never ending before it starts.</summary>
public readonly record struct TimeRange
{
    /// <exception cref="ArgumentException"><paramref name="end"/> is before <paramref name="start"/>.</exception>
    public TimeRange(DateTimeOffset start, DateTimeOffset end)
    {
        if (end < start)
        {
            throw new ArgumentException($"A time range must not end before it starts; got {start:O} to {end:O}.", nameof(end));
        }

        Start = start;
        End = end;
    }

    public DateTimeOffset Start { get; }

    public DateTimeOffset End { get; }

    public TimeSpan Length => End - Start;

    /// <summary>
    /// The length of the union of <paramref name="ranges"/> clipped to <paramref name="bounds"/>, so time two ranges
    /// share counts once.
    /// </summary>
    public static TimeSpan UnionLength(IEnumerable<TimeRange> ranges, TimeRange bounds)
    {
        ArgumentNullException.ThrowIfNull(ranges);

        IEnumerable<(DateTimeOffset Start, DateTimeOffset End)> clipped = ranges
            .Select(r => (Start: r.Start > bounds.Start ? r.Start : bounds.Start, End: r.End < bounds.End ? r.End : bounds.End))
            .Where(r => r.End > r.Start)
            .OrderBy(r => r.Start);

        TimeSpan total = TimeSpan.Zero;
        DateTimeOffset? runStart = null;
        DateTimeOffset runEnd = default;

        foreach ((DateTimeOffset start, DateTimeOffset end) in clipped)
        {
            if (runStart is not null && start <= runEnd)
            {
                runEnd = end > runEnd ? end : runEnd;
                continue;
            }

            if (runStart is { } previous)
            {
                total += runEnd - previous;
            }

            runStart = start;
            runEnd = end;
        }

        return runStart is { } last ? total + (runEnd - last) : total;
    }
}
