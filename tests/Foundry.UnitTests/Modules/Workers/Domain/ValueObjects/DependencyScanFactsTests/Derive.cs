using Foundry.Modules.Workers.Domain.ValueObjects;

using Shouldly;

using Xunit;

using static Foundry.UnitTests.Modules.Workers.Domain.ValueObjects.DependencyScanFactsTests.ScanFindings;

namespace Foundry.UnitTests.Modules.Workers.Domain.ValueObjects.DependencyScanFactsTests;

public sealed class Derive
{
    [Fact]
    public void WhenTheBaseHasNoProjectAndTheHeadAddsOne_EveryHeadFindingIsIntroduced()
    {
        // Arrange
        ToolScanReport report = ToolScanReport.FromCommits(
            DependencyScanTool.Dotnet,
            ScanStatus.NotApplicable,
            [],
            ScanStatus.Scanned,
            [Of("Newtonsoft.Json", "12.0.1")]);

        // Act
        DependencyScanFacts scan = DependencyScanFacts.Derive([report]);

        // Assert
        scan.Tools.ShouldBe([new ToolScanStatus(DependencyScanTool.Dotnet, ScanStatus.Scanned)]);
        scan.Introduced.Select(finding => finding.PackageId).ShouldBe(["Newtonsoft.Json"]);
        scan.PreExistingCount.ShouldBe(0);
    }

    [Fact]
    public void WhenTheChangeDeletesTheOnlyProject_NothingIsIntroduced()
    {
        // Arrange
        ToolScanReport report = ToolScanReport.FromCommits(
            DependencyScanTool.Dotnet,
            ScanStatus.Scanned,
            [Of("Newtonsoft.Json", "12.0.1")],
            ScanStatus.NotApplicable,
            []);

        // Act
        DependencyScanFacts scan = DependencyScanFacts.Derive([report]);

        // Assert
        scan.Introduced.ShouldBeEmpty();
        scan.PreExistingCount.ShouldBe(0);
        scan.Tools[0].Status.ShouldBe(ScanStatus.Scanned);
    }

    [Fact]
    public void WhenTheVersionMovesButTheAdvisoryStays_TheFindingIsPreExisting()
    {
        // Act
        DependencyScanFacts scan = DependencyScanFacts.Derive([Scanned([Of("P", "1.0")], [Of("P", "1.1")])]);

        // Assert
        scan.Introduced.ShouldBeEmpty();
        scan.PreExistingCount.ShouldBe(1);
    }

    [Fact]
    public void WhenTheHeadVersionHasANewAdvisory_OnlyTheNewAdvisoryIsIntroduced()
    {
        // Act
        DependencyScanFacts scan = DependencyScanFacts.Derive(
            [Scanned([Of("P", "1.0", AdvisoryX)], [Of("P", "2.0", AdvisoryY)])]);

        // Assert
        IntroducedFinding finding = scan.Introduced.ShouldHaveSingleItem();
        finding.AdvisoryUrl.ShouldBe(AdvisoryY);
        finding.ResolvedVersions.ShouldBe(["2.0"]);
        scan.PreExistingCount.ShouldBe(0);
    }

    [Fact]
    public void WhenTheSamePackageAndAdvisoryIsInSeveralProjects_OneFindingListsEveryProject()
    {
        // Act
        DependencyScanFacts scan = DependencyScanFacts.Derive(
            [Scanned([], [Of("P", "1.0", project: "src/B/B.csproj"), Of("P", "1.0", project: "src/A/A.csproj")])]);

        // Assert
        IntroducedFinding finding = scan.Introduced.ShouldHaveSingleItem();
        finding.Projects.ShouldBe(["src/A/A.csproj", "src/B/B.csproj"]);
        finding.ResolvedVersions.ShouldBe(["1.0"]);
    }

    [Fact]
    public void WhenOneKeyIsReportedAtSeveralSeverities_TheFindingTakesTheHighest()
    {
        // Act
        DependencyScanFacts scan = DependencyScanFacts.Derive(
            [Scanned([], [Of("P", "1.0", severity: ScanSeverity.Moderate), Of("P", "1.1", project: "b", severity: ScanSeverity.Critical)])]);

        // Assert
        scan.Introduced.ShouldHaveSingleItem().Severity.ShouldBe(ScanSeverity.Critical);
    }

    [Fact]
    public void WhenThePackageIdDiffersOnlyInCase_TheFindingIsPreExisting()
    {
        // Act
        DependencyScanFacts scan = DependencyScanFacts.Derive([Scanned([Of("newtonsoft.json", "1.0")], [Of("Newtonsoft.Json", "1.0")])]);

        // Assert
        scan.Introduced.ShouldBeEmpty();
        scan.PreExistingCount.ShouldBe(1);
    }

    [Fact]
    public void WhenSeveralFindingsAreIntroduced_TheyAreNumberedByPackageThenAdvisory()
    {
        // Act
        DependencyScanFacts scan = DependencyScanFacts.Derive(
            [Scanned([], [Of("zlib", "1.0"), Of("Alpha", "1.0", AdvisoryY), Of("alpha", "1.0", AdvisoryX)])]);

        // Assert
        scan.Introduced.Select(finding => (finding.Id, finding.PackageId, finding.AdvisoryUrl)).ShouldBe(
        [
            ("SF1", "alpha", AdvisoryX),
            ("SF2", "Alpha", AdvisoryY),
            ("SF3", "zlib", AdvisoryX),
        ]);
    }

    [Fact]
    public void WhenAToolFailed_ItContributesNoFindingsAndTheScanHasAFailedTool()
    {
        // Arrange
        ToolScanReport report = ToolScanReport.FromCommits(
            DependencyScanTool.Dotnet,
            ScanStatus.Failed(ScanFailureReason.Restore),
            [],
            ScanStatus.Scanned,
            [Of("P", "1.0")]);

        // Act
        DependencyScanFacts scan = DependencyScanFacts.Derive([report]);

        // Assert
        scan.Tools[0].Status.ShouldBe(ScanStatus.Failed(ScanFailureReason.Restore));
        scan.Introduced.ShouldBeEmpty();
        scan.HasFailedTool.ShouldBeTrue();
    }

    [Fact]
    public void WhenNoManifestChanged_EveryToolIsUnchanged()
    {
        // Act
        DependencyScanFacts scan = DependencyScanFacts.Unchanged();

        // Assert
        scan.Tools.ShouldAllBe(tool => tool.Status == ScanStatus.Unchanged);
        scan.Introduced.ShouldBeEmpty();
        scan.HasFailedTool.ShouldBeFalse();
    }
}
