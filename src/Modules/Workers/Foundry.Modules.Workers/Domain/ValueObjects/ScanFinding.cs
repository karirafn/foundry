namespace Foundry.Modules.Workers.Domain.ValueObjects;

/// <summary>
/// One vulnerability a Dependency Scan tool reported at one commit: a package at its resolved version in one project,
/// with an advisory. Raw, before the base and head findings are compared.
/// </summary>
public sealed record ScanFinding
{
    public ScanFinding(
        DependencyScanTool tool,
        string packageId,
        string resolvedVersion,
        ScanSeverity severity,
        string advisoryUrl,
        string project)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        ArgumentException.ThrowIfNullOrWhiteSpace(resolvedVersion);
        ArgumentException.ThrowIfNullOrWhiteSpace(advisoryUrl);
        ArgumentException.ThrowIfNullOrWhiteSpace(project);

        Tool = tool;
        PackageId = packageId;
        ResolvedVersion = resolvedVersion;
        Severity = severity;
        AdvisoryUrl = advisoryUrl;
        Project = project;
    }

    public DependencyScanTool Tool { get; }

    public string PackageId { get; }

    public string ResolvedVersion { get; }

    public ScanSeverity Severity { get; }

    /// <summary>The advisory's URL; .NET reports no advisory id, so the URL identifies the advisory.</summary>
    public string AdvisoryUrl { get; }

    public string Project { get; }

    /// <summary>
    /// What makes two findings the same vulnerability across commits: ecosystem, package and advisory. The resolved
    /// version is left out, so a patch bump still inside a vulnerable range stays pre-existing.
    /// </summary>
    public FindingKey Key => new(Tool, PackageId.ToUpperInvariant(), AdvisoryUrl);

    /// <summary>The key of a finding; NuGet package ids compare case-insensitively, so the key holds the upper-cased id.</summary>
    public readonly record struct FindingKey(DependencyScanTool Tool, string PackageId, string AdvisoryUrl);
}
