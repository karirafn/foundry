using Foundry.Modules.Workers.Contracts;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Contracts.WorkerMetricTests;

public sealed class Constructor
{
    [Fact]
    public void KeepsTheFirstTwentyRunIdsInTheOrderGiven()
    {
        // Arrange
        WorkerRunId[] runIds = [.. Enumerable.Range(0, 25).Select(_ => WorkerRunId.New())];

        // Act
        WorkerMetric metric = new(WorkerMetricIds.Friction("other"), 25m, 30, runIds);

        // Assert
        metric.RunIds.ShouldBe(runIds.Take(20));
    }

    [Fact]
    public void CarriesTheDefinitionsIdAndText()
    {
        // Act
        WorkerMetric metric = new(WorkerMetricIds.SpendByIssue, 1m, 1, []);

        // Assert
        (metric.Id, metric.Definition).ShouldBe(("workers.spend.by_issue", WorkerMetricIds.SpendByIssue.Definition));
    }

    [Fact]
    public void RejectsANegativeDenominator()
    {
        // Act & Assert
        Should.Throw<ArgumentOutOfRangeException>(() => new WorkerMetric(WorkerMetricIds.SpendByIssue, 0m, -1, []));
    }
}
