using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Contracts.WorkerMetricIdsTests;

public sealed class Direction
{
    public static TheoryData<WorkerMetricDefinition, MetricDirection> Definitions => new()
    {
        { WorkerMetricIds.Failures("implement", "timeout"), MetricDirection.LowerIsBetter },
        { WorkerMetricIds.Verdicts("implement", WorkerMetricIds.NoVerdictKey), MetricDirection.LowerIsBetter },
        { WorkerMetricIds.Verdicts("implement", "done"), MetricDirection.None },
        { WorkerMetricIds.Tokens(WorkerTokenKind.Input, WorkerRunDimension.Role, "implement"), MetricDirection.LowerIsBetter },
        { WorkerMetricIds.Cost(WorkerRunDimension.Role, "implement"), MetricDirection.LowerIsBetter },
        { WorkerMetricIds.Turns(WorkerRunDimension.Role, "implement"), MetricDirection.LowerIsBetter },
        { WorkerMetricIds.MissingBinaries("dotnet"), MetricDirection.LowerIsBetter },
        { WorkerMetricIds.FailedToolCalls("Bash"), MetricDirection.LowerIsBetter },
        { WorkerMetricIds.RunsWithMissingBinary("dotnet"), MetricDirection.LowerIsBetter },
        { WorkerMetricIds.RunsWithFailedCall("Bash"), MetricDirection.LowerIsBetter },
        { WorkerMetricIds.Friction("other"), MetricDirection.LowerIsBetter },
        { WorkerMetricIds.ReviewFindingsByCategory("correctness"), MetricDirection.LowerIsBetter },
        { WorkerMetricIds.ReviewFindingsByPrinciple("code.1"), MetricDirection.LowerIsBetter },
        { WorkerMetricIds.ReviewFindingsBySeverity("important"), MetricDirection.LowerIsBetter },
        { WorkerMetricIds.ReviewOutcomes("approved"), MetricDirection.None },
        { WorkerMetricIds.NeverUsedFailureCategoriesWindowBeyondEver, MetricDirection.None },
        { WorkerMetricIds.NeverUsedFailureCategoriesEver, MetricDirection.None },
    };

    [Theory]
    [MemberData(nameof(Definitions))]
    public void EachFigureDeclaresWhichWayIsBetter(WorkerMetricDefinition definition, MetricDirection expected)
    {
        // Assert
        definition.Direction.ShouldBe(expected);
    }

    [Fact]
    public void AMetricCarriesItsDefinitionsDirection()
    {
        // Act
        WorkerMetric metric = new(WorkerMetricIds.Friction("other"), 1m, 2, []);

        // Assert
        metric.Direction.ShouldBe(MetricDirection.LowerIsBetter);
    }
}
