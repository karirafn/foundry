namespace Foundry.Modules.Workers.Domain.ValueObjects;

/// <summary>An advisory's severity, normalized from whatever a scan tool printed. Ordered from least to most severe.</summary>
public enum ScanSeverity
{
    Unknown,
    Low,
    Moderate,
    High,
    Critical,
}

public static class ScanSeverityNormalization
{
    /// <summary>Matches <paramref name="raw"/> case-insensitively; anything unrecognised is <see cref="ScanSeverity.Unknown"/>.</summary>
    public static ScanSeverity Normalize(string? raw) => raw?.Trim().ToUpperInvariant() switch
    {
        "LOW" => ScanSeverity.Low,
        // npm audit's info level sits below low, and no lower level exists to keep it apart.
        "INFO" => ScanSeverity.Low,
        "MODERATE" => ScanSeverity.Moderate,
        "HIGH" => ScanSeverity.High,
        "CRITICAL" => ScanSeverity.Critical,
        _ => ScanSeverity.Unknown,
    };
}
