using System.Globalization;

namespace Foundry.Modules.Workers.Domain.ValueObjects;

/// <summary>
/// An <b>Introduced Finding</b>: a vulnerability at the reviewed commit whose ecosystem, package and advisory the merge
/// base did not have, numbered <c>SF&lt;n&gt;</c> for the reviewer. One finding lists every resolved version and
/// project the vulnerability appeared in.
/// </summary>
public sealed record IntroducedFinding
{
    public const string IdPrefix = "SF";

    public IntroducedFinding(
        int number,
        DependencyScanTool ecosystem,
        string packageId,
        IReadOnlyList<string> resolvedVersions,
        ScanSeverity severity,
        string advisoryUrl,
        IReadOnlyList<string> projects)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(number, 1);
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        ArgumentException.ThrowIfNullOrWhiteSpace(advisoryUrl);
        ArgumentNullException.ThrowIfNull(resolvedVersions);
        ArgumentNullException.ThrowIfNull(projects);

        if (resolvedVersions.Count == 0 || projects.Count == 0)
        {
            throw new ArgumentException("An introduced finding was reported at a resolved version in a project.");
        }

        Number = number;
        Ecosystem = ecosystem;
        PackageId = packageId;
        ResolvedVersions = [.. resolvedVersions];
        Severity = severity;
        AdvisoryUrl = advisoryUrl;
        Projects = [.. projects];
    }

    /// <summary>The finding's 1-based position in the stable order (ecosystem, package, advisory).</summary>
    public int Number { get; }

    /// <summary>The id the reviewer cites: <c>SF&lt;n&gt;</c>.</summary>
    public string Id => IdPrefix + Number.ToString(CultureInfo.InvariantCulture);

    public DependencyScanTool Ecosystem { get; }

    public string PackageId { get; }

    public IReadOnlyList<string> ResolvedVersions { get; }

    public ScanSeverity Severity { get; }

    public string AdvisoryUrl { get; }

    public IReadOnlyList<string> Projects { get; }

    public bool Equals(IntroducedFinding? other) =>
        other is not null
        && Number == other.Number
        && Ecosystem == other.Ecosystem
        && string.Equals(PackageId, other.PackageId, StringComparison.Ordinal)
        && ResolvedVersions.SequenceEqual(other.ResolvedVersions, StringComparer.Ordinal)
        && Severity == other.Severity
        && string.Equals(AdvisoryUrl, other.AdvisoryUrl, StringComparison.Ordinal)
        && Projects.SequenceEqual(other.Projects, StringComparer.Ordinal);

    public override int GetHashCode() => HashCode.Combine(Number, Ecosystem, PackageId, AdvisoryUrl);
}
