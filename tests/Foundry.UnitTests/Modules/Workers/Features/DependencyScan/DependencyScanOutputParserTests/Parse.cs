using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.DependencyScan;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.DependencyScan.DependencyScanOutputParserTests;

public sealed class Parse
{
    private const string Advisory = "https://github.com/advisories/GHSA-5crp-9r3c-p9vr";
    private const string NpmAdvisory = "https://github.com/advisories/GHSA-xvch-5gv4-984h";

    private static string Finding(string commit, string package = "Newtonsoft.Json", string version = "12.0.1") =>
        $"FOUNDRY_SCAN_FINDING dotnet {commit}\t{package}\t{version}\tHigh\t{Advisory}\tsrc/App/App.csproj";

    private static ScanStatus DotnetStatus(DependencyScanFacts scan) => StatusOf(scan, DependencyScanTool.Dotnet);

    private static ScanStatus StatusOf(DependencyScanFacts scan, DependencyScanTool tool) =>
        scan.Tools.Single(status => status.Tool == tool).Status;

    private static string NpmFinding(string commit, string version, string lockfile) =>
        $"FOUNDRY_SCAN_FINDING npm {commit}\tminimist\t{version}\tcritical\t{NpmAdvisory}\t{lockfile}";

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

    [Fact]
    public void WhenTheHeadScansCleanAndTheBaseIsNotReported_TheToolScannedWithNoFindings()
    {
        // Act
        DependencyScanFacts scan = DependencyScanOutputParser.Parse("FOUNDRY_SCAN_STATUS dotnet head scanned\n");

        // Assert
        scan.ShouldSatisfyAllConditions(
            () => DotnetStatus(scan).ShouldBe(ScanStatus.Scanned),
            () => scan.Introduced.ShouldBeEmpty(),
            () => scan.PreExistingCount.ShouldBe(0));
    }

    [Theory]
    [InlineData("FOUNDRY_SCAN_FINDING dotnet head\tNewtonsoft.Json\t12.0.1\tHigh\thttps://a\tsrc/A.csproj\nFOUNDRY_SCAN_STATUS dotnet head scanned")]
    [InlineData("FOUNDRY_SCAN_FINDING dotnet base\tNewtonsoft.Json\t12.0.1\tHigh\thttps://a\tsrc/A.csproj\nFOUNDRY_SCAN_STATUS dotnet head scanned")]
    [InlineData("FOUNDRY_SCAN_STATUS dotnet head not_applicable")]
    [InlineData("FOUNDRY_SCAN_STATUS dotnet head failed restore")]
    public void WhenTheBaseIsNotReportedAndTheHeadDidNotScanClean_TheToolFailedWithMalformedOutput(string log)
    {
        // Act / Assert
        DotnetStatus(DependencyScanOutputParser.Parse(log)).ShouldBe(ScanStatus.Failed(ScanFailureReason.MalformedOutput));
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

    [Fact]
    public void WhenNpmScansBothCommits_TheNpmToolScannedBesideDotnet()
    {
        // Act
        DependencyScanFacts scan = DependencyScanOutputParser.Parse(string.Join('\n',
            "FOUNDRY_SCAN_STATUS dotnet base not_applicable",
            "FOUNDRY_SCAN_STATUS npm base scanned",
            "FOUNDRY_SCAN_STATUS dotnet head not_applicable",
            "FOUNDRY_SCAN_STATUS npm head scanned"));

        // Assert
        scan.Tools.ShouldBe(
        [
            new ToolScanStatus(DependencyScanTool.Dotnet, ScanStatus.NotApplicable),
            new ToolScanStatus(DependencyScanTool.Npm, ScanStatus.Scanned),
        ]);
    }

    [Fact]
    public void WhenNpmStatusLinesAreMissing_OnlyNpmFailedWithMalformedOutput()
    {
        // Act
        DependencyScanFacts scan = DependencyScanOutputParser.Parse(
            "FOUNDRY_SCAN_STATUS dotnet base scanned\nFOUNDRY_SCAN_STATUS dotnet head scanned\n");

        // Assert
        scan.ShouldSatisfyAllConditions(
            () => StatusOf(scan, DependencyScanTool.Dotnet).ShouldBe(ScanStatus.Scanned),
            () => StatusOf(scan, DependencyScanTool.Npm).ShouldBe(ScanStatus.Failed(ScanFailureReason.MalformedOutput)));
    }

    [Fact]
    public void WhenAnNpmAdvisoryIsInTwoLockfilesAtTheHeadOnly_ItIsOneIntroducedFindingListingBoth()
    {
        // Act
        DependencyScanFacts scan = DependencyScanOutputParser.Parse(string.Join('\n',
            "FOUNDRY_SCAN_STATUS dotnet base not_applicable",
            "FOUNDRY_SCAN_STATUS npm base not_applicable",
            "FOUNDRY_SCAN_STATUS dotnet head not_applicable",
            NpmFinding("head", "0.0.8", "api/package-lock.json"),
            NpmFinding("head", "1.2.0", "web/package-lock.json"),
            "FOUNDRY_SCAN_STATUS npm head scanned"));

        // Assert
        scan.Introduced.ShouldHaveSingleItem().ShouldBe(new IntroducedFinding(
            1,
            DependencyScanTool.Npm,
            "minimist",
            ["0.0.8", "1.2.0"],
            ScanSeverity.Critical,
            NpmAdvisory,
            ["api/package-lock.json", "web/package-lock.json"]));
    }

    [Fact]
    public void WhenAnNpmAdvisoryIsAtBothCommits_ItIsPreExisting()
    {
        // Act
        DependencyScanFacts scan = DependencyScanOutputParser.Parse(string.Join('\n',
            "FOUNDRY_SCAN_STATUS dotnet base not_applicable",
            NpmFinding("base", "1.2.0", "package-lock.json"),
            "FOUNDRY_SCAN_STATUS npm base scanned",
            "FOUNDRY_SCAN_STATUS dotnet head not_applicable",
            NpmFinding("head", "1.2.5", "package-lock.json"),
            "FOUNDRY_SCAN_STATUS npm head scanned"));

        // Assert
        scan.ShouldSatisfyAllConditions(
            () => scan.Introduced.ShouldBeEmpty(),
            () => scan.PreExistingCount.ShouldBe(1));
    }

    [Fact]
    public void WhenDotnetAndNpmBothIntroduceFindings_DotnetFindingsAreNumberedFirst()
    {
        // Act
        DependencyScanFacts scan = DependencyScanOutputParser.Parse(string.Join('\n',
            "FOUNDRY_SCAN_STATUS dotnet base scanned",
            "FOUNDRY_SCAN_STATUS npm base scanned",
            NpmFinding("head", "1.2.0", "package-lock.json"),
            Finding("head"),
            "FOUNDRY_SCAN_STATUS dotnet head scanned",
            "FOUNDRY_SCAN_STATUS npm head scanned"));

        // Assert
        scan.Introduced.Select(finding => (finding.Id, finding.Ecosystem, finding.PackageId)).ShouldBe(
        [
            ("SF1", DependencyScanTool.Dotnet, "Newtonsoft.Json"),
            ("SF2", DependencyScanTool.Npm, "minimist"),
        ]);
    }
}
