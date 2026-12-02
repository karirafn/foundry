using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Shared;

namespace Foundry.Modules.Improvement.Domain.Measurements;

internal static class MetricDirectionTokens
{
    public static TokenTable<MetricDirection> Table { get; } = new(
        ("none", MetricDirection.None),
        ("lower_is_better", MetricDirection.LowerIsBetter),
        ("higher_is_better", MetricDirection.HigherIsBetter));
}
