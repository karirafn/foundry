using System.Text.Json;

using Foundry.Modules.Improvement.Domain.Packet;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;
using Foundry.WebApi.Persistence;

using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Improvement.Features.MetricsPacketBuilderTests;

public sealed class Trend : MetricsPacketBuilderFixture
{
    private static readonly WorkerMetricDefinition Figure =
        new("workers.trend_figure", "(1) A test figure; denominator: its runs.", MetricDirection.LowerIsBetter);

    /// <summary>Monday 2026-11-23 00:00 UTC, the latest ISO week finished before <see cref="MetricsPacketBuilderFixture.Now"/>.</summary>
    private static readonly DateTimeOffset LatestWeek = new(2026, 11, 23, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task AFigureWhoseLatestWeekIsBeyondItsEarlierWeeksIsMarkedWorseWithItsMedianAndWeekValue()
    {
        // Arrange
        await StoreWeeksAsync(Figure, LatestWeek.AddDays(-28), [100m, 100m, 100m, 100m, 150m]);
        Workers.Metrics.Add(new WorkerMetric(Figure, 120m, 40, []));

        // Act
        MetricsPacket packet = await BuildAsync();

        // Assert
        Entry(packet, Figure.Id).Trend.ShouldBe(new MetricTrend(100m, 150m, TrendMark.Worse));
    }

    [Fact]
    public async Task FewerThanFourEarlierWeeksGiveNoTrend()
    {
        // Arrange
        await StoreWeeksAsync(Figure, LatestWeek.AddDays(-21), [100m, 100m, 100m, 150m]);
        Workers.Metrics.Add(new WorkerMetric(Figure, 120m, 40, []));

        // Act
        MetricsPacket packet = await BuildAsync();

        // Assert
        Entry(packet, Figure.Id).Trend.ShouldBeNull();
    }

    [Fact]
    public async Task WeeksBeforeTheEightWeekBaselineAreLeftOut()
    {
        // Arrange: nine earlier weeks; with the oldest the median would be 100.
        await StoreWeeksAsync(Figure, LatestWeek.AddDays(-63), [100m, 900m, 900m, 900m, 900m, 100m, 100m, 100m, 100m, 100m]);
        Workers.Metrics.Add(new WorkerMetric(Figure, 120m, 40, []));

        // Act
        MetricsPacket packet = await BuildAsync();

        // Assert: the eight weeks before the latest are four of 900 and four of 100.
        Entry(packet, Figure.Id).Trend.ShouldNotBeNull().Median.ShouldBe(500m);
    }

    [Fact]
    public async Task WeeksStoredUnderAnotherDefinitionAreNotHistory()
    {
        // Arrange
        WorkerMetricDefinition older = new(Figure.Id, "(1) The figure as it was defined before.", MetricDirection.LowerIsBetter);
        await StoreWeeksAsync(older, LatestWeek.AddDays(-28), [100m, 100m, 100m, 100m]);
        await StoreWeeksAsync(Figure, LatestWeek, [150m]);
        Workers.Metrics.Add(new WorkerMetric(Figure, 120m, 40, []));

        // Act
        MetricsPacket packet = await BuildAsync();

        // Assert
        Entry(packet, Figure.Id).Trend.ShouldBeNull();
    }

    [Fact]
    public async Task WithNoStoredLatestWeekThereIsNoTrend()
    {
        // Arrange
        await StoreWeeksAsync(Figure, LatestWeek.AddDays(-35), [100m, 100m, 100m, 100m, 100m]);
        Workers.Metrics.Add(new WorkerMetric(Figure, 120m, 40, []));

        // Act
        MetricsPacket packet = await BuildAsync();

        // Assert
        Entry(packet, Figure.Id).Trend.ShouldBeNull();
    }

    [Fact]
    public async Task ALatestWeekOverFewerThanFiveSamplesHasNoTrend()
    {
        // Arrange
        await StoreWeeksAsync(Figure, LatestWeek.AddDays(-28), [100m, 100m, 100m, 100m, 150m], denominator: 4);
        Workers.Metrics.Add(new WorkerMetric(Figure, 120m, 40, []));

        // Act
        MetricsPacket packet = await BuildAsync();

        // Assert
        Entry(packet, Figure.Id).Trend.ShouldBeNull();
    }

    [Fact]
    public async Task AnEntryWithNoDataInTheWindowHasNoTrend()
    {
        // Arrange
        await StoreWeeksAsync(Figure, LatestWeek.AddDays(-28), [100m, 100m, 100m, 100m, 150m]);
        Workers.Metrics.Add(new WorkerMetric(Figure, null, 0, [], noData: true));

        // Act
        MetricsPacket packet = await BuildAsync();

        // Assert
        Entry(packet, Figure.Id).Trend.ShouldBeNull();
    }

    [Fact]
    public async Task TheTrendIsStoredWithThePacketAndWrittenToTheRolesJson()
    {
        // Arrange
        await StoreWeeksAsync(Figure, LatestWeek.AddDays(-28), [100m, 100m, 100m, 100m, 150m]);
        Workers.Metrics.Add(new WorkerMetric(Figure, 120m, 40, []));
        MetricsPacket built = await BuildAsync();

        // Act
        await using FoundryDbContext db = CreateDbContext();
        MetricsPacket stored = await db.Set<MetricsPacket>().AsNoTracking().SingleAsync(p => p.Id == built.Id, Ct);

        // Assert
        Entry(stored, Figure.Id).Trend.ShouldBe(new MetricTrend(100m, 150m, TrendMark.Worse));
        JsonElement trend = RoleEntry(stored, Figure.Id).GetProperty("trend");
        (trend.GetProperty("median").GetDecimal(), trend.GetProperty("value").GetDecimal(), trend.GetProperty("mark").GetString())
            .ShouldBe((100m, 150m, "worse"));
    }

    [Fact]
    public async Task AnEntryWithNoTrendHasNoTrendFieldInTheRolesJson()
    {
        // Arrange
        Workers.Metrics.Add(new WorkerMetric(Figure, 120m, 40, []));

        // Act
        MetricsPacket packet = await BuildAsync();

        // Assert
        RoleEntry(packet, Figure.Id).TryGetProperty("trend", out _).ShouldBeFalse();
    }

    [Fact]
    public void AnEntryStoredBeforeTrendsExistedHasNoTrend()
    {
        // Arrange
        const string stored = """
            [{"id":"workers.trend_figure","definition":"(1) Old text.","value":1,"denominator":2,"no_data":false,
              "unknown_count":0,"is_new":false,"run_ids":[],"issue_ids":[],"repository_id":null,"items":[]}]
            """;

        // Act
        MetricEntry entry = PacketJson.DeserializeEntries(stored).ShouldHaveSingleItem();

        // Assert
        entry.Trend.ShouldBeNull();
    }

    private static JsonElement RoleEntry(MetricsPacket packet, string id)
    {
        using JsonDocument document = JsonDocument.Parse(packet.ToJson());
        return document.RootElement.GetProperty("entries").EnumerateArray()
            .Single(e => e.GetProperty("id").GetString() == id)
            .Clone();
    }

    /// <summary>Stores one week of <paramref name="definition"/> per value from <paramref name="firstWeek"/> on.</summary>
    private async Task StoreWeeksAsync(
        WorkerMetricDefinition definition,
        DateTimeOffset firstWeek,
        decimal[] values,
        int denominator = 40)
    {
        for (int week = 0; week < values.Length; week++)
        {
            Workers.Metrics.Clear();
            Workers.Metrics.Add(new WorkerMetric(definition, values[week], denominator, []));
            await StoreWeekSnapshotAsync(firstWeek.AddDays(7 * week));
        }

        Workers.Metrics.Clear();
    }
}
