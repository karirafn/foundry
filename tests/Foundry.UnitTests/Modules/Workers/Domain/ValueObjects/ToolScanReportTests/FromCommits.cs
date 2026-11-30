using Foundry.Modules.Workers.Domain.ValueObjects;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Domain.ValueObjects.ToolScanReportTests;

public sealed class FromCommits
{
    [Fact]
    public void WhenTheBaseFailsAndTheHeadScans_TheToolFailsWithTheBaseReason()
    {
        // Act
        ToolScanReport report = Combine(ScanStatus.Failed(ScanFailureReason.Restore), ScanStatus.Scanned);

        // Assert
        report.Status.ShouldBe(ScanStatus.Failed(ScanFailureReason.Restore));
    }

    [Fact]
    public void WhenBothCommitsFail_TheToolTakesTheBaseReason()
    {
        // Act
        ToolScanReport report = Combine(
            ScanStatus.Failed(ScanFailureReason.ToolError),
            ScanStatus.Failed(ScanFailureReason.Restore));

        // Assert
        report.Status.ShouldBe(ScanStatus.Failed(ScanFailureReason.ToolError));
    }

    [Fact]
    public void WhenOnlyTheHeadFails_TheToolFailsWithTheHeadReason()
    {
        // Act
        ToolScanReport report = Combine(ScanStatus.NotApplicable, ScanStatus.Failed(ScanFailureReason.MalformedOutput));

        // Assert
        report.Status.ShouldBe(ScanStatus.Failed(ScanFailureReason.MalformedOutput));
    }

    [Fact]
    public void WhenNeitherCommitHasAProject_TheToolIsNotApplicable()
    {
        // Act / Assert
        Combine(ScanStatus.NotApplicable, ScanStatus.NotApplicable).Status.ShouldBe(ScanStatus.NotApplicable);
    }

    [Fact]
    public void WhenOneCommitScanned_TheToolScanned()
    {
        // Act / Assert
        Combine(ScanStatus.NotApplicable, ScanStatus.Scanned).Status.ShouldBe(ScanStatus.Scanned);
    }

    [Fact]
    public void WhenACommitIsUnchanged_Throws()
    {
        // Act / Assert
        Should.Throw<ArgumentException>(() => Combine(ScanStatus.Unchanged, ScanStatus.Scanned));
    }

    private static ToolScanReport Combine(ScanStatus baseStatus, ScanStatus headStatus) =>
        ToolScanReport.FromCommits(DependencyScanTool.Dotnet, baseStatus, [], headStatus, []);
}
