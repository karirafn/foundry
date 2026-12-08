using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Features.DispatchPauses;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Metrics.WorkerMetricsQueriesTests;

/// <summary>
/// Pauses close at the wall-clock time of the call, so each window here is placed around the time the test ran.
/// </summary>
public sealed class DispatchPauseIntervals : WorkerMetricsQueriesFixture
{
    private readonly DateTimeOffset _now = DateTimeOffset.UtcNow;

    [Fact]
    public async Task AClosedHostIntervalIsReturnedWithItsHostAndTimes()
    {
        // Arrange
        DispatchPause pause = await SeedPauseAsync();
        pause.PauseHost("GitLab.com", _now.AddHours(-2));
        await Db.SaveChangesAsync(Ct);
        pause.ClearHostPause("gitlab.com");
        await Db.SaveChangesAsync(Ct);

        // Act
        DispatchPauseHistory history = await Sut.GetDispatchPauseIntervalsAsync(_now.AddDays(-1), _now.AddHours(1), Ct);

        // Assert
        PauseInterval interval = history.Intervals.ShouldHaveSingleItem();
        (interval.Reason, interval.Host, interval.StartedAt).ShouldBe((PauseIntervalReason.Host, "gitlab.com", _now.AddHours(-2)));
        interval.EndedAt.ShouldNotBeNull().ShouldBeGreaterThanOrEqualTo(_now);
    }

    [Fact]
    public async Task AnOpenIntervalIsReturnedWithNoEnd()
    {
        // Arrange
        DispatchPause pause = await SeedPauseAsync();
        pause.PausePackageProxy(_now.AddHours(-3));
        await Db.SaveChangesAsync(Ct);

        // Act
        DispatchPauseHistory history = await Sut.GetDispatchPauseIntervalsAsync(_now.AddDays(-1), _now.AddHours(1), Ct);

        // Assert
        history.Intervals.ShouldBe([new PauseInterval(PauseIntervalReason.PackageProxy, null, _now.AddHours(-3), null)]);
    }

    [Fact]
    public async Task EachReasonMapsToItsContractReason()
    {
        // Arrange
        DispatchPause pause = await SeedPauseAsync();
        pause.PauseDispatch();
        pause.SetUsageLimitResetsAt(_now.AddHours(5));
        await Db.SaveChangesAsync(Ct);

        // Act
        DispatchPauseHistory history = await Sut.GetDispatchPauseIntervalsAsync(_now.AddDays(-1), _now.AddHours(1), Ct);

        // Assert
        history.Intervals.Select(interval => interval.Reason)
            .ShouldBe([PauseIntervalReason.Operator, PauseIntervalReason.UsageLimit], ignoreOrder: true);
    }

    [Fact]
    public async Task AnIntervalThatEndedBeforeTheWindowIsLeftOut()
    {
        // Arrange
        DispatchPause pause = await SeedPauseAsync();
        pause.PauseHost("gitlab.com", _now.AddHours(-2));
        await Db.SaveChangesAsync(Ct);
        pause.ClearHostPause("gitlab.com");
        await Db.SaveChangesAsync(Ct);
        DateTimeOffset from = DateTimeOffset.UtcNow.AddMinutes(1);

        // Act
        DispatchPauseHistory history = await Sut.GetDispatchPauseIntervalsAsync(from, from.AddHours(1), Ct);

        // Assert
        history.Intervals.ShouldBeEmpty();
    }

    [Fact]
    public async Task AnIntervalStartingAtTheWindowsEndIsLeftOut()
    {
        // Arrange
        DispatchPause pause = await SeedPauseAsync();
        pause.PausePackageProxy(_now.AddHours(1));
        await Db.SaveChangesAsync(Ct);

        // Act
        DispatchPauseHistory history = await Sut.GetDispatchPauseIntervalsAsync(_now.AddDays(-1), _now.AddHours(1), Ct);

        // Assert
        history.Intervals.ShouldBeEmpty();
    }

    [Fact]
    public async Task TheHistoryCarriesWhenIntervalRecordingBegan()
    {
        // Arrange
        DispatchPause pause = await SeedPauseAsync();

        // Act
        DispatchPauseHistory history = await Sut.GetDispatchPauseIntervalsAsync(_now.AddDays(-1), _now.AddHours(1), Ct);

        // Assert
        history.IntervalsRecordedSince.ShouldBe(pause.IntervalsRecordedSince);
    }

    [Fact]
    public async Task WithNoDispatchPauseRowNothingWasRecordedSoNoTimeIsKnown()
    {
        // Act
        DispatchPauseHistory history = await Sut.GetDispatchPauseIntervalsAsync(_now.AddDays(-1), _now.AddHours(1), Ct);

        // Assert
        (history.IntervalsRecordedSince, history.Intervals.Count).ShouldBe((DateTimeOffset.MaxValue, 0));
    }

    [Fact]
    public async Task AWindowThatDoesNotEndAfterItStartsIsRejected()
    {
        // Act & Assert
        await Should.ThrowAsync<ArgumentException>(() => Sut.GetDispatchPauseIntervalsAsync(_now, _now, Ct));
    }

    private async Task<DispatchPause> SeedPauseAsync()
    {
        Db.Set<DispatchPause>().Add(DispatchPause.Create());
        await Db.SaveChangesAsync(Ct);
        return (await Db.FindDispatchPauseAsync(Ct)).ShouldNotBeNull();
    }
}
