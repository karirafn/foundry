using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Shared;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Metrics.WorkerMetricsQueriesTests;

public sealed class Spend : WorkerMetricsQueriesFixture
{
    [Fact]
    public async Task TokensCostAndTurnsAreSummedOverTheRunsThatRecordedThem()
    {
        // Arrange
        await CompleteAsync(Active(), T0, Summary(turns: 10, cost: 1.5m, input: 100, cacheRead: 1000, cacheCreation: 200, output: 50));
        await FailAsync(Active(), T0, summary: Summary(turns: 4, cost: 0.25m, input: 10, cacheRead: 20, cacheCreation: 30, output: 40));
        await CompleteAsync(Active(), T0);

        // Act
        WorkerRunMetrics metrics = await MetricsAsync();

        // Assert
        WorkerMetricDefinition[] definitions =
        [
            WorkerMetricIds.Tokens(WorkerTokenKind.Input, WorkerRunDimension.Role, "implement"),
            WorkerMetricIds.Tokens(WorkerTokenKind.CacheRead, WorkerRunDimension.Role, "implement"),
            WorkerMetricIds.Tokens(WorkerTokenKind.CacheCreation, WorkerRunDimension.Role, "implement"),
            WorkerMetricIds.Tokens(WorkerTokenKind.Output, WorkerRunDimension.Role, "implement"),
            WorkerMetricIds.Cost(WorkerRunDimension.Role, "implement"),
            WorkerMetricIds.Turns(WorkerRunDimension.Role, "implement"),
        ];
        definitions.Select(definition => Metric(metrics, definition))
            .Select(metric => (metric.Value, metric.Denominator, metric.UnknownCount))
            .ShouldBe([(110m, 2, 1), (1020m, 2, 1), (230m, 2, 1), (90m, 2, 1), (1.75m, 2, 1), (14m, 2, 1)]);
    }

    [Fact]
    public async Task AFigureNoRunRecordedIsUnknownNotZero()
    {
        // Arrange
        await CompleteAsync(Active(WorkerRole.Review), T0);

        // Act
        WorkerRunMetrics metrics = await MetricsAsync();

        // Assert
        WorkerMetric metric = Metric(metrics, WorkerMetricIds.Cost(WorkerRunDimension.Role, "review"));
        (metric.Value, metric.Denominator, metric.UnknownCount).ShouldBe((null, 0, 1));
    }

    [Fact]
    public async Task ABucketOneRunDidNotRecordCountsThatRunAsUnknownInThatBucketOnly()
    {
        // Arrange
        await CompleteAsync(Active(), T0, Summary(cacheRead: null));

        // Act
        WorkerRunMetrics metrics = await MetricsAsync();

        // Assert
        WorkerMetric cacheRead = Metric(metrics, WorkerMetricIds.Tokens(WorkerTokenKind.CacheRead, WorkerRunDimension.Role, "implement"));
        WorkerMetric output = Metric(metrics, WorkerMetricIds.Tokens(WorkerTokenKind.Output, WorkerRunDimension.Role, "implement"));
        cacheRead.ShouldSatisfyAllConditions(
            () => (cacheRead.Value, cacheRead.UnknownCount).ShouldBe((null, 1)),
            () => (output.Value, output.UnknownCount).ShouldBe((50m, 0)));
    }

    [Fact]
    public async Task SpendIsGroupedByTheRunsDemandModelAndKind()
    {
        // Arrange
        CompletedRun run = await CompleteAsync(
            Active(runModel: new RunModel(ImplementDemand.Routine, "claude-sonnet-5-5", "high"), context: new DispatchContext.Fresh("feat/1-test-issue")),
            T0,
            Summary(cost: 2m));

        // Act
        WorkerRunMetrics metrics = await MetricsAsync();

        // Assert
        WorkerMetricDefinition[] definitions =
        [
            WorkerMetricIds.Cost(WorkerRunDimension.Demand, "routine"),
            WorkerMetricIds.Cost(WorkerRunDimension.Model, "claude-sonnet-5-5"),
            WorkerMetricIds.Cost(WorkerRunDimension.Kind, "fresh"),
        ];
        definitions.Select(definition => Metric(metrics, definition))
            .Select(metric => (metric.Value, metric.RunIds.Single()))
            .ShouldBe([(2m, run.Id), (2m, run.Id), (2m, run.Id)]);
    }

    [Fact]
    public async Task ALegacyRunWithNoDemandModelOrKindLandsInTheUnknownBucket()
    {
        // Arrange
        await CompleteAsync(Active(), T0, Summary(cost: 3m));

        // Act
        WorkerRunMetrics metrics = await MetricsAsync();

        // Assert
        WorkerRunDimension[] dimensions = [WorkerRunDimension.Demand, WorkerRunDimension.Model, WorkerRunDimension.Kind];
        dimensions.Select(dimension => Metric(metrics, WorkerMetricIds.Cost(dimension, WorkerMetricIds.UnknownKey)).Value)
            .ShouldBe([3m, 3m, 3m]);
    }

    [Fact]
    public async Task ARunWithTheAccountDefaultModelIsGroupedUnderDefault()
    {
        // Arrange
        await CompleteAsync(Active(runModel: new RunModel(null, string.Empty, string.Empty)), T0, Summary(cost: 1m));

        // Act
        WorkerRunMetrics metrics = await MetricsAsync();

        // Assert
        Metric(metrics, WorkerMetricIds.Cost(WorkerRunDimension.Model, WorkerMetricIds.DefaultModelKey)).Value.ShouldBe(1m);
    }

    [Fact]
    public async Task SpendIsReturnedPerIssueWithTheIssuesId()
    {
        // Arrange
        IssueId issueId = IssueId.New();
        await CompleteAsync(Active(issueId: issueId), T0, Summary(cost: 1m));
        await FailAsync(Active(WorkerRole.Review, issueId), T0, summary: Summary(cost: 0.5m));
        await CompleteAsync(Active(), T0, Summary(cost: 4m));

        // Act
        WorkerRunMetrics metrics = await MetricsAsync();

        // Assert
        List<WorkerMetric> perIssue = [.. metrics.Metrics.Where(metric => metric.Id == WorkerMetricIds.SpendByIssue.Id)];
        WorkerMetric issueSpend = perIssue.Single(metric => metric.IssueId == issueId.Value);
        perIssue.ShouldSatisfyAllConditions(
            () => perIssue.Count.ShouldBe(2),
            () => (issueSpend.Value, issueSpend.Denominator, issueSpend.RunIds.Count).ShouldBe((1.5m, 2, 2)));
    }
    [Fact]
    public async Task CostIsSummedPerPreparedRepositoryKeyedOnTheRunsStoredRepositoryId()
    {
        // Arrange
        MonitoredRepositoryId first = MonitoredRepositoryId.New();
        MonitoredRepositoryId second = MonitoredRepositoryId.New();
        CompletedRun firstRun = await CompleteAsync(Prepared(first), T0, Summary(cost: 1m));
        FailedRun unrecorded = await FailAsync(Prepared(first), T0);
        await CompleteAsync(Prepared(second), T0, Summary(cost: 4m));

        // Act
        WorkerRunMetrics metrics = await MetricsAsync();

        // Assert
        WorkerMetric firstCost = Metric(metrics, WorkerMetricIds.Cost(WorkerRunDimension.Repository, first.Value.ToString()));
        WorkerMetric secondCost = Metric(metrics, WorkerMetricIds.Cost(WorkerRunDimension.Repository, second.Value.ToString()));
        metrics.ShouldSatisfyAllConditions(
            () => (firstCost.Value, firstCost.Denominator, firstCost.UnknownCount).ShouldBe((1m, 1, 1)),
            () => firstCost.RepositoryId.ShouldBe(first),
            () => firstCost.RunIds.ShouldBe([firstRun.Id, unrecorded.Id], ignoreOrder: true),
            () => (secondCost.Value, secondCost.RepositoryId).ShouldBe((4m, second)));
    }

    [Fact]
    public async Task ARunWithNoPreparedRepositoryIsInNoRepositorysCost()
    {
        // Arrange
        MonitoredRepositoryId repository = MonitoredRepositoryId.New();
        await CompleteAsync(Prepared(repository), T0, Summary(cost: 2m));
        await CompleteAsync(Active(), T0, Summary(cost: 5m));
        await CompleteAsync(Active(), T0);

        // Act
        WorkerRunMetrics metrics = await MetricsAsync();

        // Assert
        List<WorkerMetric> byRepository = [.. metrics.Metrics.Where(metric => metric.Family == "workers.cost.by_repository.*")];
        byRepository.Select(metric => (metric.Key, metric.Value, metric.Denominator, metric.UnknownCount))
            .ShouldBe([(repository.Value.ToString(), 2m, 1, 0)]);
    }

    private static ActiveRun Prepared(MonitoredRepositoryId repositoryId)
    {
        StartingRun starting = Starting();
        starting.RecordPreparedBase(new RunBase(CommitSha.From("1111111111111111111111111111111111111111"), null), repositoryId);
        return starting.Activate(ContainerId.From("container-test"), null, MonitoredRepositoryId.New());
    }
}
