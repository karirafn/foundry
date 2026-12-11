using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Contracts.WorkerMetricIdsTests;

public sealed class RepositoryDimension
{
    [Fact]
    public void CostByRepositoryIsAKeyedFamilyWhoseIdEndsInTheRepositoryId()
    {
        // Arrange
        string repositoryId = Guid.NewGuid().ToString();

        // Act
        WorkerMetricDefinition cost = WorkerMetricIds.Cost(WorkerRunDimension.Repository, repositoryId);

        // Assert
        cost.ShouldSatisfyAllConditions(
            () => cost.Id.ShouldBe($"workers.cost.by_repository.{repositoryId}"),
            () => cost.Family.ShouldBe("workers.cost.by_repository.*"),
            () => cost.Key.ShouldBe(repositoryId),
            () => cost.Direction.ShouldBe(MetricDirection.LowerIsBetter),
            () => cost.Definition.ShouldBe(
                $"(6) Cost in USD of the runs in the window whose repository is {repositoryId}; unknown: those runs with "
                + "no recorded cost; denominator: those runs with a recorded cost."));
    }

    [Fact]
    public void TokensRejectTheRepositoryDimension()
    {
        // Act
        ArgumentOutOfRangeException exception = Should.Throw<ArgumentOutOfRangeException>(
            () => WorkerMetricIds.Tokens(WorkerTokenKind.Input, WorkerRunDimension.Repository, "key"));

        // Assert
        exception.ShouldSatisfyAllConditions(
            () => exception.ParamName.ShouldBe("dimension"),
            () => exception.Message.ShouldStartWith("Repository is a dimension of cost only."));
    }

    [Fact]
    public void TurnsRejectTheRepositoryDimension()
    {
        // Act
        ArgumentOutOfRangeException exception = Should.Throw<ArgumentOutOfRangeException>(
            () => WorkerMetricIds.Turns(WorkerRunDimension.Repository, "key"));

        // Assert
        exception.ShouldSatisfyAllConditions(
            () => exception.ParamName.ShouldBe("dimension"),
            () => exception.Message.ShouldStartWith("Repository is a dimension of cost only."));
    }
}
