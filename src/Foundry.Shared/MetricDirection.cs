namespace Foundry.Shared;

/// <summary>
/// Which way a rate figure improves, declared with the figure's definition. <see cref="None"/> marks a figure whose
/// change is neither good nor bad on its own, such as a share of outcomes or a percentile, so it never decides whether
/// a change helped.
/// </summary>
public enum MetricDirection
{
    None,
    LowerIsBetter,
    HigherIsBetter,
}
