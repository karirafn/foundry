using Foundry.Modules.Workers.Domain.ValueObjects;

namespace Foundry.UnitTests.Modules.Workers.Domain.ValueObjects.DependencyScanFactsTests;

internal static class ScanFindings
{
    public const string AdvisoryX = "https://github.com/advisories/GHSA-xxxx-xxxx-xxxx";
    public const string AdvisoryY = "https://github.com/advisories/GHSA-yyyy-yyyy-yyyy";

    public static ScanFinding Of(
        string packageId,
        string version,
        string advisory = AdvisoryX,
        string project = "src/App/App.csproj",
        ScanSeverity severity = ScanSeverity.High) =>
        new(DependencyScanTool.Dotnet, packageId, version, severity, advisory, project);

    public static ToolScanReport Scanned(ScanFinding[] baseFindings, ScanFinding[] headFindings) =>
        ToolScanReport.FromCommits(DependencyScanTool.Dotnet, ScanStatus.Scanned, baseFindings, ScanStatus.Scanned, headFindings);
}
