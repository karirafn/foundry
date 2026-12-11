using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Features.DispatchPauses;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Metrics.WorkerMetricsQueriesTests;

/// <summary>
/// Interval recording begins when the pause row is created, at the wall clock, so each window starts at that time.
/// </summary>
public sealed class DispatchPausedHours : WorkerMetricsQueriesFixture
{
    private static readonly string[] Reasons = ["operator", "usage_limit", "host", "package_proxy"];

    [Fact]
    public async Task AnOpenIntervalIsCutAtTheWindowsEndAndDowntimeIsLeftOut()
    {
        // Arrange
        DateTimeOffset since = await SeedPauseAsync(pause => pause.PausePackageProxy(pause.IntervalsRecordedSince));
        await SeedSessionAsync(since.AddDays(-1), since.AddHours(1));
        await SeedSessionAsync(since.AddHours(3), since.AddHours(10));

        // Act
        WorkerRunMetrics metrics = await Sut.GetRunMetricsAsync(since, since.AddHours(5), Ct);

        // Assert
        WorkerMetric proxy = Metric(metrics, WorkerMetricIds.DispatchPausedHours("package_proxy"));
        (proxy.Value, proxy.Denominator, proxy.NoData).ShouldBe((3m, null, false));
    }

    [Fact]
    public async Task OnlyTimeAfterTheFirstRecordedSessionIsMeasured()
    {
        // Arrange
        DateTimeOffset since = await SeedPauseAsync(pause => pause.PausePackageProxy(pause.IntervalsRecordedSince));
        await SeedSessionAsync(since.AddHours(2), since.AddHours(10));

        // Act
        WorkerRunMetrics metrics = await Sut.GetRunMetricsAsync(since, since.AddHours(5), Ct);

        // Assert
        Metric(metrics, WorkerMetricIds.DispatchPausedHours("package_proxy")).Value.ShouldBe(3m);
    }

    [Fact]
    public async Task AReasonWithNoIntervalIsZeroHours()
    {
        // Arrange
        DateTimeOffset since = await SeedPauseAsync(pause => pause.PausePackageProxy(pause.IntervalsRecordedSince));
        await SeedSessionAsync(since.AddDays(-1), since.AddDays(1));

        // Act
        WorkerRunMetrics metrics = await Sut.GetRunMetricsAsync(since, since.AddHours(5), Ct);

        // Assert
        Metric(metrics, WorkerMetricIds.DispatchPausedHours("operator")).Value.ShouldBe(0m);
    }

    [Fact]
    public async Task WithNoRecordedSessionEveryReasonHasNoData()
    {
        // Arrange
        DateTimeOffset since = await SeedPauseAsync(pause => pause.PausePackageProxy(pause.IntervalsRecordedSince));

        // Act
        WorkerRunMetrics metrics = await Sut.GetRunMetricsAsync(since, since.AddHours(5), Ct);

        // Assert
        Reasons.Select(reason => Metric(metrics, WorkerMetricIds.DispatchPausedHours(reason)))
            .Select(metric => (metric.Value, metric.NoData))
            .ShouldBe(Reasons.Select(_ => ((decimal?)null, true)));
    }

    private async Task<DateTimeOffset> SeedPauseAsync(Action<DispatchPause> pausing)
    {
        Db.Set<DispatchPause>().Add(DispatchPause.Create());
        await Db.SaveChangesAsync(Ct);
        DispatchPause pause = (await Db.FindDispatchPauseAsync(Ct)).ShouldNotBeNull();
        pausing(pause);
        await Db.SaveChangesAsync(Ct);
        return pause.IntervalsRecordedSince;
    }
}
