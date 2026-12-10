namespace Foundry.Modules.Monitoring.Contracts;

/// <summary>
/// Something that will make the repository Ineligible if it continues, shown beside its eligibility without changing
/// it. Computed when the repository is read, never stored.
/// </summary>
public sealed record EligibilityWarningInfo(string Rule, string Description)
{
    public const string PackageSourceUnreachableGraceRulePrefix = "package-source-unreachable-grace";

    public static string PackageSourceUnreachableGraceRule(string url) =>
        $"{PackageSourceUnreachableGraceRulePrefix}:{url}";

    /// <summary>
    /// The line naming when the source stopped answering, why, and when it blocks dispatch, in UTC, for example
    /// "The package source https://… is unreachable since 15:35 UTC (probe timed out); blocks dispatch at 16:35 UTC
    /// if it continues."
    /// </summary>
    public static string PackageSourceUnreachableGraceDescription(
        string url,
        DateTimeOffset since,
        string reason,
        DateTimeOffset blocksAt) =>
        $"The package source {url} is unreachable since {since.UtcDateTime:yyyy-MM-dd HH:mm} UTC ({reason}); "
        + $"blocks dispatch at {blocksAt.UtcDateTime:yyyy-MM-dd HH:mm} UTC if it continues.";
}
