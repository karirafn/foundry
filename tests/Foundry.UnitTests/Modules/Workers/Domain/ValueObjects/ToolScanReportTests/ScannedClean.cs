using Foundry.Modules.Workers.Domain.ValueObjects;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Domain.ValueObjects.ToolScanReportTests;

public sealed class ScannedClean
{
    [Fact]
    public void TheToolScannedWithNoFindingsAtEitherCommit()
    {
        // Act
        ToolScanReport report = ToolScanReport.ScannedClean(DependencyScanTool.Npm);

        // Assert
        report.ShouldSatisfyAllConditions(
            () => report.Tool.ShouldBe(DependencyScanTool.Npm),
            () => report.Status.ShouldBe(ScanStatus.Scanned),
            () => report.BaseFindings.ShouldBeEmpty(),
            () => report.HeadFindings.ShouldBeEmpty());
    }
}
