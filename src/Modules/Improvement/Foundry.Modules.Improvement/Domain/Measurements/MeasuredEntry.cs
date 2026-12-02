using Foundry.Modules.Improvement.Domain.Intake;
using Foundry.Shared;

namespace Foundry.Modules.Improvement.Domain.Measurements;

/// <summary>
/// One cited entry compared over the before-window and the after-window. It decides the outcome only when it is a rate
/// with a declared direction in both windows and the after-window counted at least
/// <see cref="ImprovementThresholds.MeasurementMinimumRuns"/> in its denominator; otherwise it is shown only.
/// </summary>
internal sealed class MeasuredEntry
{
    // Private parameterless constructor for EF Core materialization.
    private MeasuredEntry()
    {
    }

    public Guid Id { get; private set; }

    public string EntryId { get; private set; } = string.Empty;

    public string Definition { get; private set; } = string.Empty;

    public MetricDirection Direction { get; private set; }

    public bool Decides { get; private set; }

    public decimal? BeforeValue { get; private set; }

    public decimal? BeforeDenominator { get; private set; }

    public decimal? AfterValue { get; private set; }

    public decimal? AfterDenominator { get; private set; }

    public WindowFigure Before => new(BeforeValue, BeforeDenominator, Direction);

    public WindowFigure After => new(AfterValue, AfterDenominator, Direction);

    /// <summary>Whether the after rate is strictly better than the before rate in the entry's direction.</summary>
    public bool Improved => (Before.Rate, After.Rate, Direction) switch
    {
        ({ } before, { } after, MetricDirection.LowerIsBetter) => after < before,
        ({ } before, { } after, MetricDirection.HigherIsBetter) => after > before,
        _ => false,
    };

    public static MeasuredEntry Compare(string entryId, string definition, WindowFigure before, WindowFigure after)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entryId);
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);

        // An entry absent from one window takes its direction from the window it appeared in.
        MetricDirection direction = after.Direction != MetricDirection.None ? after.Direction : before.Direction;

        return new MeasuredEntry
        {
            Id = Guid.CreateVersion7(),
            EntryId = entryId,
            Definition = definition,
            Direction = direction,
            Decides = direction != MetricDirection.None
                && before.Rate is not null
                && after.Rate is not null
                && after.Denominator >= ImprovementThresholds.MeasurementMinimumRuns,
            BeforeValue = before.Value,
            BeforeDenominator = before.Denominator,
            AfterValue = after.Value,
            AfterDenominator = after.Denominator,
        };
    }
}
