using Foundry.Modules.Issues.Contracts;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Contracts.IssueMetricTests;

public sealed class Constructor
{
    [Fact]
    public void KeepsTheFirstTwentyIssueIdsInTheOrderGiven()
    {
        // Arrange
        IssueId[] issueIds = [.. Enumerable.Range(0, 25).Select(_ => IssueId.New())];

        // Act
        IssueMetric metric = new(IssueMetricIds.FlakyChecks, 25m, 30, issueIds);

        // Assert
        metric.IssueIds.ShouldBe(issueIds.Take(20));
    }

    [Fact]
    public void CarriesTheDefinitionsIdAndText()
    {
        // Act
        IssueMetric metric = new(IssueMetricIds.FlakyChecks, 1m, 1, []);

        // Assert
        (metric.Id, metric.Definition).ShouldBe(("issues.flaky_checks", IssueMetricIds.FlakyChecks.Definition));
    }

    [Fact]
    public void RejectsANegativeDenominator()
    {
        // Act & Assert
        Should.Throw<ArgumentOutOfRangeException>(() => new IssueMetric(IssueMetricIds.FlakyChecks, 0m, -1, []));
    }
}
