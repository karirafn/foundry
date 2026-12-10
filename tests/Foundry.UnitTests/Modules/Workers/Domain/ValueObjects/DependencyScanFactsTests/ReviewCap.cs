using Foundry.Modules.Workers.Domain.ValueObjects;

using Shouldly;

using Xunit;

using static Foundry.UnitTests.Modules.Workers.Domain.ValueObjects.DependencyScanFactsTests.ScanFindings;

namespace Foundry.UnitTests.Modules.Workers.Domain.ValueObjects.DependencyScanFactsTests;

public sealed class ReviewCap
{
    private static DependencyScanFacts ScanOf(params ScanFinding[] head) =>
        DependencyScanFacts.Derive([Scanned([], head)]);

    private static ScanFinding[] Many(int count, ScanSeverity severity, string prefix) =>
        [.. Enumerable.Range(1, count).Select(n => Of($"{prefix}{n:D4}", "1.0", severity: severity))];

    [Fact]
    public void TheCap_Is200()
    {
        // Assert
        DependencyScanFacts.MaxReviewedFindings.ShouldBe(200);
    }

    [Fact]
    public void WhenTheScanHasExactlyTheCap_SuppliesEveryFinding()
    {
        // Act
        DependencyScanFacts scan = ScanOf(Many(DependencyScanFacts.MaxReviewedFindings, ScanSeverity.Low, "P"));

        // Assert
        scan.ShouldSatisfyAllConditions(
            () => scan.SuppliedToReview.Count.ShouldBe(DependencyScanFacts.MaxReviewedFindings),
            () => scan.NotSuppliedToReview.ShouldBeEmpty());
    }

    [Fact]
    public void WhenTheScanExceedsTheCap_SuppliesTheMostSevereThenLowestNumbered_InNumberOrder()
    {
        // Arrange: 100 low and 100 high findings, then one critical and one unknown; SF numbers follow package order.
        DependencyScanFacts scan = ScanOf(
        [
            .. Many(100, ScanSeverity.Low, "A"),
            .. Many(100, ScanSeverity.High, "B"),
            Of("C0001", "1.0", severity: ScanSeverity.Critical),
            Of("D0001", "1.0", severity: ScanSeverity.Unknown),
            Of("D0002", "1.0", severity: ScanSeverity.Unknown),
        ]);

        // Act
        int[] supplied = [.. scan.SuppliedToReview.Select(finding => finding.Number)];
        int[] notSupplied = [.. scan.NotSuppliedToReview.Select(finding => finding.Number)];

        // Assert: both unknown findings and the highest-numbered low are out.
        scan.ShouldSatisfyAllConditions(
            () => supplied.Length.ShouldBe(DependencyScanFacts.MaxReviewedFindings),
            () => supplied.ShouldBe([.. supplied.Order()]),
            () => notSupplied.ShouldBe([100, 202, 203]),
            () => scan.Introduced.Count.ShouldBe(203));
    }
}
