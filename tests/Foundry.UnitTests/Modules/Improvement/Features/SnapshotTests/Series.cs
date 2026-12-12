using Foundry.Modules.Improvement.Domain.Packet;
using Foundry.Modules.Improvement.Domain.Snapshots;
using Foundry.Modules.Improvement.Features.Statistics;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Modules.Workers.Contracts;
using Foundry.UnitTests.Modules.Improvement.Features.Suggestions;
using Foundry.Shared;
using Foundry.WebApi.Persistence;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Improvement.Features.SnapshotTests;

public sealed class Series : SnapshotFixture
{
    private static readonly string CostPerIssue = ImprovementMetricIds.CostPerCompletedIssue.Id;

    private IReadOnlyList<MonitoredRepositoryListing> Listed { get; set; } = [];

    [Theory]
    [InlineData(null, "day")]
    [InlineData("", "day")]
    [InlineData(".*", "day")]
    [InlineData("improvement.track_record", "month")]
    [InlineData("improvement.track_record", null)]
    public void AMissingIdOrBucketIsRefused(string? ids, string? bucket)
    {
        // Act
        Result<GetMetricSeries.Request> parsed = GetMetricSeries.Parse(
            ids is null ? null : [ids],
            bucket,
            LastWeek,
            Wednesday);

        // Assert
        parsed.ShouldBeOfType<Result<GetMetricSeries.Request>.Failure>();
    }

    [Fact]
    public void ARangeThatDoesNotEndAfterItStartsIsRefused()
    {
        // Act
        Result<GetMetricSeries.Request> parsed = GetMetricSeries.Parse([CostPerIssue], "day", Wednesday, Wednesday);

        // Assert
        parsed.ShouldBeOfType<Result<GetMetricSeries.Request>.Failure>().Error.Message.ShouldContain("end after");
    }

    [Theory]
    [InlineData("day", 90, true)]
    [InlineData("day", 91, false)]
    [InlineData("week", 260 * 7, true)]
    [InlineData("week", (260 * 7) + 1, false)]
    public void ARangeIsBoundedTo90DailyOr260WeeklyBuckets(string bucket, int days, bool accepted)
    {
        // Act
        Result<GetMetricSeries.Request> parsed = GetMetricSeries.Parse([CostPerIssue], bucket, LastWeek, LastWeek.AddDays(days));

        // Assert
        (parsed is Result<GetMetricSeries.Request>.Success).ShouldBe(accepted);
    }

    [Fact]
    public void IdsAreReadFromRepeatedAndCommaSeparatedValues()
    {
        // Act
        GetMetricSeries.Request request = Parsed(["a.b, c.d", "e.*"], "day");

        // Assert
        request.Ids.ShouldBe(["a.b", "c.d", "e.*"]);
    }

    [Fact]
    public async Task ReturnsTheStoredDailyPointsWithTheEntrysDirectionAndDefinitionAndTheOpenDayComputedLive()
    {
        // Arrange
        Workers.FirstRunCreatedAt = LastWeek.AddDays(7);
        await Service().TickForTest(Ct);

        // Act
        GetMetricSeries.Response response = await ReadAsync(Parsed([CostPerIssue], "day", LastWeek.AddDays(8), LastWeek.AddDays(10)));

        // Assert
        GetMetricSeries.SeriesResponse series = response.Series.ShouldHaveSingleItem();
        (series.Id, series.Direction, series.Definition).ShouldBe(
            (CostPerIssue, "lower", ImprovementMetricIds.CostPerCompletedIssue.Definition));
        series.Points.Select(p => (p.BucketStart, p.NoData, p.Live)).ShouldBe(
        [
            (LastWeek.AddDays(8), true, false),
            (LastWeek.AddDays(9), true, true),
        ]);
    }

    [Fact]
    public async Task AFamilySelectsEveryStoredEntryWithItsPrefix()
    {
        // Arrange
        Workers.FirstRunCreatedAt = LastWeek;
        Workers.Metrics.Add(new WorkerMetric(WorkerMetricIds.Failures("implement", "timeout"), 1m, 4, []));
        Workers.Metrics.Add(new WorkerMetric(WorkerMetricIds.Failures("review", "timeout"), 2m, 4, []));
        await Service().TickForTest(Ct);

        // Act
        GetMetricSeries.Response response = await ReadAsync(Parsed(["workers.failures.implement.*"], "week", LastWeek, LastWeek.AddDays(7)));

        // Assert
        GetMetricSeries.SeriesResponse series = response.Series.ShouldHaveSingleItem();
        (series.Id, series.Key, series.Direction).ShouldBe(("workers.failures.implement.timeout", "timeout", "lower"));
        GetMetricSeries.PointResponse point = series.Points.ShouldHaveSingleItem();
        (point.BucketStart, point.Value, point.Denominator, point.Live).ShouldBe((LastWeek, 1m, 4m, false));
    }

    [Fact]
    public async Task AnEntryWithNoDirectionReadsAsNone()
    {
        // Arrange
        Workers.FirstRunCreatedAt = LastWeek.AddDays(8);
        await Service().TickForTest(Ct);

        // Act
        GetMetricSeries.Response response = await ReadAsync(
            Parsed([ImprovementMetricIds.SettingsAtDefault.Id], "day", LastWeek.AddDays(8), LastWeek.AddDays(9)));

        // Assert
        response.Series.ShouldHaveSingleItem().Direction.ShouldBe("none");
    }

    [Fact]
    public async Task ARepositorySeriesNamesItsRepositoryBySlugEvenAfterItsRemoval()
    {
        // Arrange
        MonitoredRepositoryId removed = MonitoredRepositoryId.New();
        MonitoredRepositoryId unresolved = MonitoredRepositoryId.New();
        Workers.FirstRunCreatedAt = LastWeek;
        Workers.Metrics.Add(new WorkerMetric(
            WorkerMetricIds.Cost(WorkerRunDimension.Repository, removed.Value.ToString()), 3m, null, [], repositoryId: removed));
        Workers.Metrics.Add(new WorkerMetric(
            WorkerMetricIds.Cost(WorkerRunDimension.Repository, unresolved.Value.ToString()), 1m, null, [], repositoryId: unresolved));
        await Service().TickForTest(Ct);
        Listed = [new MonitoredRepositoryListing(removed, "acme/gone")];

        // Act
        GetMetricSeries.Response response = await ReadAsync(
            Parsed(["workers.cost.by_repository.*"], "week", LastWeek, LastWeek.AddDays(7)));

        // Assert
        response.Series.Select(s => (s.RepositoryId, s.RepositorySlug)).OrderBy(s => s.RepositorySlug).ShouldBe(
        [
            (unresolved.Value, null),
            (removed.Value, "acme/gone"),
        ]);
    }

    [Fact]
    public async Task ASeriesWithNoRepositoryHasNoSlug()
    {
        // Arrange
        Workers.FirstRunCreatedAt = LastWeek;
        await Service().TickForTest(Ct);

        // Act
        GetMetricSeries.Response response = await ReadAsync(Parsed([CostPerIssue], "week", LastWeek, LastWeek.AddDays(7)));

        // Assert
        response.Series.ShouldHaveSingleItem().RepositorySlug.ShouldBeNull();
    }

    private static GetMetricSeries.Request Parsed(string[] ids, string bucket, DateTimeOffset? from = null, DateTimeOffset? to = null) =>
        GetMetricSeries.Parse(ids, bucket, from ?? LastWeek, to ?? Wednesday)
            .ShouldBeOfType<Result<GetMetricSeries.Request>.Success>().Value;

    private async Task<GetMetricSeries.Response> ReadAsync(GetMetricSeries.Request request)
    {
        await using FoundryDbContext db = CreateDbContext();
        return await GetMetricSeries.ReadAsync(
            request,
            db,
            Builder(db),
            new RecordingSuggestionBroadcaster.StubRepositoryList(Listed),
            Clock.Now,
            Ct);
    }
}
