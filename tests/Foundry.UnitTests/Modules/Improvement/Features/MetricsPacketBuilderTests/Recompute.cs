using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;
using Foundry.UnitTests.Modules.Improvement.Domain.MeasurementTests;
using Foundry.WebApi.Persistence;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Improvement.Features.MetricsPacketBuilderTests;

public sealed class Recompute : MetricsPacketBuilderFixture
{
    private static readonly DateTimeOffset From = Now.AddDays(-90);
    private static readonly DateTimeOffset To = Now.AddDays(-60);

    [Fact]
    public async Task WhenTheWindowProducesTheEntry_ReturnsItWithTheSameIdAndDefinitionOverThatWindow()
    {
        // Arrange
        WorkerMetricDefinition definition = WorkerMetricIds.Failures("review", "timeout");
        Workers.Metrics.Add(new WorkerMetric(definition, 4m, 9, []));

        // Act
        Result<MetricEntry> result = await RecomputeAsync(definition.Id, From, To);

        // Assert
        MetricEntry entry = result.ShouldBeOfType<Result<MetricEntry>.Success>().Value;
        (entry.Id.Value, entry.Definition, entry.Value, entry.Denominator).ShouldBe((definition.Id, definition.Definition, 4m, 9m));
        Workers.Windows.ShouldBe([(From, To)]);
    }

    [Fact]
    public async Task WhenTheEntryIsTheModulesOwn_RecomputesItOverThatWindow()
    {
        // Act
        Result<MetricEntry> result = await RecomputeAsync("improvement.cost_per_completed_issue", From, To);

        // Assert
        MetricEntry entry = result.ShouldBeOfType<Result<MetricEntry>.Success>().Value;
        entry.NoData.ShouldBeTrue();
    }

    [Fact]
    public async Task WhenTheWindowDoesNotProduceTheEntry_FailsWithUnknownMetricEntry()
    {
        // Act
        Result<MetricEntry> result = await RecomputeAsync("workers.failures.review.timeout", From, To);

        // Assert
        result.ShouldBeOfType<Result<MetricEntry>.Failure>().Error.Code.ShouldBe("Improvement.UnknownMetricEntry");
    }

    [Fact]
    public async Task WhenTheWindowEndsBeforeItStarts_FailsWithInvalidWindow()
    {
        // Act
        Result<MetricEntry> result = await RecomputeAsync("settings.never_used.at_default", To, From);

        // Assert
        result.ShouldBeOfType<Result<MetricEntry>.Failure>().Error.Code.ShouldBe("Improvement.InvalidWindow");
        Workers.Windows.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenASourceFigureDeclaresADirection_TheEntryCarriesIt()
    {
        // Arrange
        WorkerMetricDefinition definition = WorkerMetricIds.Failures("review", "timeout");
        Workers.Metrics.Add(new WorkerMetric(definition, 4m, 9, []));

        // Act
        Result<MetricEntry> result = await RecomputeAsync(definition.Id, From, To);

        // Assert
        result.ShouldBeOfType<Result<MetricEntry>.Success>().Value.Direction.ShouldBe(MetricDirection.LowerIsBetter);
    }

    [Fact]
    public async Task WhenAnIssueFigureDeclaresADirection_TheEntryCarriesIt()
    {
        // Arrange
        Issues.Metrics.Add(new IssueMetric(IssueMetricIds.DemandingWithoutRevision, 3m, 5, []));

        // Act
        Result<MetricEntry> result = await RecomputeAsync(IssueMetricIds.DemandingWithoutRevision.Id, From, To);

        // Assert
        result.ShouldBeOfType<Result<MetricEntry>.Success>().Value.Direction.ShouldBe(MetricDirection.HigherIsBetter);
    }

    [Theory]
    [InlineData("improvement.cost_per_completed_issue", MetricDirection.LowerIsBetter)]
    [InlineData("monitoring.missed_webhook_changes.review", MetricDirection.LowerIsBetter)]
    [InlineData("settings.never_used.at_default", MetricDirection.None)]
    public async Task WhenTheEntryIsTheModulesOwn_ItCarriesItsDeclaredDirection(string id, MetricDirection expected)
    {
        // Act
        Result<MetricEntry> result = await RecomputeAsync(id, From, To);

        // Assert
        result.ShouldBeOfType<Result<MetricEntry>.Success>().Value.Direction.ShouldBe(expected);
    }

    [Fact]
    public async Task WhenNoSuggestionIsMeasured_TheTrackRecordEntryHasNoData()
    {
        // Act
        Result<MetricEntry> result = await RecomputeAsync("improvement.track_record", From, To);

        // Assert
        MetricEntry entry = result.ShouldBeOfType<Result<MetricEntry>.Success>().Value;
        (entry.NoData, entry.Direction, entry.Items.Count).ShouldBe((true, MetricDirection.None, 0));
    }

    [Fact]
    public async Task WhenSuggestionsAreMeasured_TheTrackRecordEntryCountsHelpedOverDecided()
    {
        // Arrange
        Suggestion helped = TrackRecordDocument.Measured(afterValue: 1m, Now.AddDays(-2));
        Suggestion notHelped = TrackRecordDocument.Measured(afterValue: 9m, Now.AddDays(-1));
        await using (FoundryDbContext dbContext = CreateDbContext())
        {
            dbContext.Set<Suggestion>().AddRange(helped, notHelped);
            await dbContext.SaveChangesAsync(Ct);
        }

        // Act
        Result<MetricEntry> result = await RecomputeAsync("improvement.track_record", From, To);

        // Assert
        MetricEntry entry = result.ShouldBeOfType<Result<MetricEntry>.Success>().Value;
        entry.ShouldSatisfyAllConditions(
            () => (entry.Value, entry.Denominator, entry.NoData).ShouldBe((1m, 2m, false)),
            () => entry.Items.ShouldBe([$"{notHelped.Id.Value} no_improvement", $"{helped.Id.Value} helped"]),
            () => entry.Definition.ShouldStartWith("(15) "));
    }
}
