using Foundry.Modules.Improvement.Domain.ValueObjects;

namespace Foundry.Modules.Improvement.Domain.Packet;

internal enum TrendMark
{
    Steady,
    Worse,
    Better,
}

internal static class TrendMarkTokens
{
    public static TokenTable<TrendMark> Table { get; } = new(
        ("steady", TrendMark.Steady),
        ("worse", TrendMark.Worse),
        ("better", TrendMark.Better));
}

/// <summary>
/// How a figure's latest finished week compares with the weeks before it: the baseline's <see cref="Median"/>, the
/// latest week's <see cref="Value"/> and the <see cref="Mark"/> <see cref="TrendRule"/> gave it.
/// </summary>
internal sealed record MetricTrend(decimal Median, decimal Value, TrendMark Mark);
