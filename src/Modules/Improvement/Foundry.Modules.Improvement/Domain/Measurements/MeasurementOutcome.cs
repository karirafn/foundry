using Foundry.Modules.Improvement.Domain.ValueObjects;

namespace Foundry.Modules.Improvement.Domain.Measurements;

/// <summary>Whether a merged suggestion helped, judged on the rates of the entries it cited before and after it took effect.</summary>
internal enum MeasurementOutcome
{
    Helped,
    NoImprovement,
    InsufficientData,
}

internal static class MeasurementOutcomeTokens
{
    public static TokenTable<MeasurementOutcome> Table { get; } = new(
        ("helped", MeasurementOutcome.Helped),
        ("no_improvement", MeasurementOutcome.NoImprovement),
        ("insufficient_data", MeasurementOutcome.InsufficientData));

    /// <summary>The outcome as a person reads it.</summary>
    public static string Display(MeasurementOutcome outcome) => Table.ToToken(outcome).Replace('_', ' ');
}
