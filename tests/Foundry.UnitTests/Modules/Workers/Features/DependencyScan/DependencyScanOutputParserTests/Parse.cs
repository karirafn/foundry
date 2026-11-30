using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.DependencyScan;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.DependencyScan.DependencyScanOutputParserTests;

public sealed class Parse
{
    private const string Advisory = "https://github.com/advisories/GHSA-5crp-9r3c-p9vr";

    private static string Finding(string commit, string package = "Newtonsoft.Json", string version = "12.0.1") =>
        $"FOUNDRY_SCAN_FINDING dotnet {commit}\t{package}\t{version}\tHigh\t{Advisory}\tsrc/App/App.csproj";

    private static ScanStatus DotnetStatus(DependencyScanFacts scan) =>
        scan.Tools.ShouldHaveSingleItem().Status;

    [Fact]
    public void WhenBothCommitsScanClean_TheToolScannedWithNoFindings()
    {
        // Act
        DependencyScanFacts scan = DependencyScanOutputParser.Parse(
            "restoring...\nFOUNDRY_SCAN_STATUS dotnet base scanned\nFOUNDRY_SCAN_STATUS dotnet head scanned\n");

        // Assert
        DotnetStatus(scan).ShouldBe(ScanStatus.Scanned);
        scan.Introduced.ShouldBeEmpty();
        scan.PreExistingCount.ShouldBe(0);
    }

    [Fact]
    public void WhenAFindingIsAtTheHeadOnly_ItIsIntroduced()
    {
        // Act
        DependencyScanFacts scan = DependencyScanOutputParser.Parse(string.Join('\n',
            "FOUNDRY_SCAN_STATUS dotnet base scanned",
            Finding("head"),
            "FOUNDRY_SCAN_STATUS dotnet head scanned"));

        // Assert
        IntroducedFinding finding = scan.Introduced.ShouldHaveSingleItem();
        finding.ShouldBe(new IntroducedFinding(
            1,
            DependencyScanTool.Dotnet,
            "Newtonsoft.Json",
            ["12.0.1"],
            ScanSeverity.High,
            Advisory,
            ["src/App/App.csproj"]));
    }

    [Fact]
    public void WhenDockerPrefixesEachLineWithATimestamp_TheLinesStillParse()
    {
        // Act
        DependencyScanFacts scan = DependencyScanOutputParser.Parse(string.Join('\n',
            "2026-11-30T12:00:00.123456789Z restoring...",
            "2026-11-30T12:00:01.123456789Z FOUNDRY_SCAN_STATUS dotnet base scanned",
            "2026-11-30T12:00:02.123456789Z " + Finding("head"),
            "2026-11-30T12:00:03Z FOUNDRY_SCAN_STATUS dotnet head scanned"));

        // Assert
        DotnetStatus(scan).ShouldBe(ScanStatus.Scanned);
        scan.Introduced.ShouldHaveSingleItem().PackageId.ShouldBe("Newtonsoft.Json");
    }

    [Fact]
    public void WhenAFindingIsAtBothCommits_ItIsPreExisting()
    {
        // Act
        DependencyScanFacts scan = DependencyScanOutputParser.Parse(string.Join("\r\n",
            Finding("base"),
            "FOUNDRY_SCAN_STATUS dotnet base scanned",
            Finding("head", version: "12.0.2"),
            "FOUNDRY_SCAN_STATUS dotnet head scanned"));

        // Assert
        scan.Introduced.ShouldBeEmpty();
        scan.PreExistingCount.ShouldBe(1);
    }

    [Fact]
    public void WhenTheRestoreFailedAtTheBase_TheToolFailedWithRestore()
    {
        // Act
        DependencyScanFacts scan = DependencyScanOutputParser.Parse(
            "FOUNDRY_SCAN_STATUS dotnet base failed restore\nFOUNDRY_SCAN_STATUS dotnet head scanned\n");

        // Assert
        DotnetStatus(scan).ShouldBe(ScanStatus.Failed(ScanFailureReason.Restore));
    }

    [Fact]
    public void WhenNeitherCommitHasAProject_TheToolIsNotApplicable()
    {
        // Act
        DependencyScanFacts scan = DependencyScanOutputParser.Parse(
            "FOUNDRY_SCAN_STATUS dotnet base not_applicable\nFOUNDRY_SCAN_STATUS dotnet head not_applicable\n");

        // Assert
        DotnetStatus(scan).ShouldBe(ScanStatus.NotApplicable);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("FOUNDRY_SCAN_STATUS dotnet base scanned")]
    public void WhenAStatusLineIsMissing_TheToolFailedWithMalformedOutput(string? log)
    {
        // Act / Assert
        DotnetStatus(DependencyScanOutputParser.Parse(log)).ShouldBe(ScanStatus.Failed(ScanFailureReason.MalformedOutput));
    }

    [Theory]
    [InlineData("FOUNDRY_SCAN_STATUS dotnet base scanned\nFOUNDRY_SCAN_STATUS dotnet base scanned\nFOUNDRY_SCAN_STATUS dotnet head scanned")]
    [InlineData("FOUNDRY_SCAN_STATUS dotnet base scanned\nFOUNDRY_SCAN_STATUS dotnet head finished")]
    [InlineData("FOUNDRY_SCAN_STATUS dotnet base scanned\nFOUNDRY_SCAN_STATUS dotnet head failed timeout")]
    [InlineData("FOUNDRY_SCAN_STATUS dotnet base scanned\nFOUNDRY_SCAN_STATUS dotnet middle scanned\nFOUNDRY_SCAN_STATUS dotnet head scanned")]
    [InlineData("FOUNDRY_SCAN_STATUS dotnet base scanned\nFOUNDRY_SCAN_STATUS dotnet head scanned\nFOUNDRY_SCAN_FINDING dotnet head\tNewtonsoft.Json\t12.0.1\tHigh")]
    [InlineData("FOUNDRY_SCAN_STATUS dotnet base scanned\nFOUNDRY_SCAN_STATUS dotnet head scanned\nFOUNDRY_SCAN_FINDING dotnet head\tNewtonsoft.Json\t\tHigh\thttps://a\tsrc/A.csproj")]
    [InlineData("FOUNDRY_SCAN_STATUS dotnet base scanned\nFOUNDRY_SCAN_STATUS dotnet head scanned\nFOUNDRY_SCAN_SOMETHING")]
    [InlineData("FOUNDRY_SCAN_STATUS dotnet base scanned\nFOUNDRY_SCAN_STATUS dotnet head scanned\nFOUNDRY_SCAN_STATUS cargo head scanned")]
    public void WhenAScanLineIsMalformedOrRepeated_TheToolFailedWithMalformedOutput(string log)
    {
        // Act / Assert
        DotnetStatus(DependencyScanOutputParser.Parse(log)).ShouldBe(ScanStatus.Failed(ScanFailureReason.MalformedOutput));
    }

    [Fact]
    public void WhenAFindingBelongsToACommitThatDidNotScan_TheToolFailedWithMalformedOutput()
    {
        // Act
        DependencyScanFacts scan = DependencyScanOutputParser.Parse(string.Join('\n',
            "FOUNDRY_SCAN_STATUS dotnet base not_applicable",
            Finding("base"),
            "FOUNDRY_SCAN_STATUS dotnet head scanned"));

        // Assert
        DotnetStatus(scan).ShouldBe(ScanStatus.Failed(ScanFailureReason.MalformedOutput));
    }

    [Fact]
    public void WhenTheSeverityIsUnrecognised_TheFindingIsUnknown()
    {
        // Act
        DependencyScanFacts scan = DependencyScanOutputParser.Parse(string.Join('\n',
            "FOUNDRY_SCAN_STATUS dotnet base scanned",
            $"FOUNDRY_SCAN_FINDING dotnet head\tP\t1.0\tSevere\t{Advisory}\ta.csproj",
            "FOUNDRY_SCAN_STATUS dotnet head scanned"));

        // Assert
        scan.Introduced.ShouldHaveSingleItem().Severity.ShouldBe(ScanSeverity.Unknown);
    }
}
