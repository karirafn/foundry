using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Modules.Workers.Domain.Entities;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Metrics.WorkerMetricsQueriesTests;

public sealed class DowntimeIntervals : WorkerMetricsQueriesFixture
{
    [Fact]
    public async Task WithNoSessionNothingIsRecordedAndNoDowntimeIsReported()
    {
        // Act
        DowntimeHistory history = await Sut.GetDowntimeIntervalsAsync(WindowStart, WindowEnd, Ct);

        // Assert
        (history.SessionsRecordedSince, history.Intervals.Count).ShouldBe((DateTimeOffset.MaxValue, 0));
    }

    [Fact]
    public async Task SessionsAreRecordedSinceTheEarliestSessionStarted()
    {
        // Arrange
        await SeedSessionAsync(T0.AddHours(2), T0.AddHours(3));
        await SeedSessionAsync(T0, T0.AddHours(1));

        // Act
        DowntimeHistory history = await Sut.GetDowntimeIntervalsAsync(WindowStart, WindowEnd, Ct);

        // Assert
        history.SessionsRecordedSince.ShouldBe(T0);
    }

    [Fact]
    public async Task TheGapBetweenTwoSessionsRunsFromTheFirstLastSeenAtToTheNextStart()
    {
        // Arrange
        await SeedSessionAsync(T0, T0.AddHours(8));
        await SeedSessionAsync(T0.AddHours(23), T0.AddHours(24));

        // Act
        DowntimeHistory history = await Sut.GetDowntimeIntervalsAsync(WindowStart, WindowEnd.AddDays(1), Ct);

        // Assert
        history.Intervals.ShouldBe([new DowntimeInterval(T0.AddHours(8), T0.AddHours(23))]);
    }

    [Fact]
    public async Task AGapIsClippedToTheWindow()
    {
        // Arrange
        await SeedSessionAsync(T0, T0.AddHours(2));
        await SeedSessionAsync(T0.AddHours(10), T0.AddHours(11));

        // Act
        DowntimeHistory history = await Sut.GetDowntimeIntervalsAsync(T0.AddHours(4), T0.AddHours(6), Ct);

        // Assert
        history.Intervals.ShouldBe([new DowntimeInterval(T0.AddHours(4), T0.AddHours(6))]);
    }

    [Fact]
    public async Task AGapOutsideTheWindowIsLeftOut()
    {
        // Arrange
        await SeedSessionAsync(T0, T0.AddHours(2));
        await SeedSessionAsync(T0.AddHours(3), T0.AddHours(11));

        // Act
        DowntimeHistory history = await Sut.GetDowntimeIntervalsAsync(T0.AddHours(4), T0.AddHours(6), Ct);

        // Assert
        history.Intervals.ShouldBeEmpty();
    }

    [Fact]
    public async Task GapsAreReturnedOldestFirst()
    {
        // Arrange
        await SeedSessionAsync(T0.AddHours(6), T0.AddHours(7));
        await SeedSessionAsync(T0, T0.AddHours(1));
        await SeedSessionAsync(T0.AddHours(3), T0.AddHours(4));

        // Act
        DowntimeHistory history = await Sut.GetDowntimeIntervalsAsync(WindowStart, WindowEnd, Ct);

        // Assert
        history.Intervals.ShouldBe(
        [
            new DowntimeInterval(T0.AddHours(1), T0.AddHours(3)),
            new DowntimeInterval(T0.AddHours(4), T0.AddHours(6)),
        ]);
    }

    [Fact]
    public async Task OverlappingSessionsAreMergedSoNoGapIsReportedWithinThem()
    {
        // Arrange
        await SeedSessionAsync(T0, T0.AddHours(5));
        await SeedSessionAsync(T0.AddHours(1), T0.AddHours(2));
        await SeedSessionAsync(T0.AddHours(3), T0.AddHours(6));
        await SeedSessionAsync(T0.AddHours(8), T0.AddHours(9));

        // Act
        DowntimeHistory history = await Sut.GetDowntimeIntervalsAsync(WindowStart, WindowEnd, Ct);

        // Assert
        history.Intervals.ShouldBe([new DowntimeInterval(T0.AddHours(6), T0.AddHours(8))]);
    }

    [Fact]
    public async Task ASessionStartingExactlyWhenThePreviousWasLastSeenLeavesNoGap()
    {
        // Arrange
        await SeedSessionAsync(T0, T0.AddHours(1));
        await SeedSessionAsync(T0.AddHours(1), T0.AddHours(2));

        // Act
        DowntimeHistory history = await Sut.GetDowntimeIntervalsAsync(WindowStart, WindowEnd, Ct);

        // Assert
        history.Intervals.ShouldBeEmpty();
    }

    [Fact]
    public async Task TimeBeforeTheFirstSessionIsNotDowntime()
    {
        // Arrange
        await SeedSessionAsync(T0, T0.AddHours(1));

        // Act
        DowntimeHistory history = await Sut.GetDowntimeIntervalsAsync(WindowStart, T0.AddMinutes(30), Ct);

        // Assert
        history.Intervals.ShouldBeEmpty();
    }

    [Fact]
    public async Task TheLatestSessionIsRunningSoNoStretchAfterItsLastSeenAtIsReported()
    {
        // Arrange
        await SeedSessionAsync(T0, T0.AddHours(1));
        await SeedSessionAsync(T0.AddHours(2), T0.AddHours(3));

        // Act
        DowntimeHistory history = await Sut.GetDowntimeIntervalsAsync(WindowStart, WindowEnd, Ct);

        // Assert
        history.Intervals.ShouldBe([new DowntimeInterval(T0.AddHours(1), T0.AddHours(2))]);
    }

    [Fact]
    public async Task AWindowEndingBeforeTheLatestSessionStartsHasItsTailCoveredByTheGapBeforeIt()
    {
        // Arrange
        await SeedSessionAsync(T0, T0.AddHours(1));
        await SeedSessionAsync(WindowEnd.AddHours(9), WindowEnd.AddHours(10));

        // Act
        DowntimeHistory history = await Sut.GetDowntimeIntervalsAsync(WindowStart, WindowEnd, Ct);

        // Assert
        history.Intervals.ShouldBe([new DowntimeInterval(T0.AddHours(1), WindowEnd)]);
    }

    [Fact]
    public async Task AWindowThatDoesNotEndAfterItStartsIsRejected()
    {
        // Act & Assert
        await Should.ThrowAsync<ArgumentException>(() => Sut.GetDowntimeIntervalsAsync(WindowStart, WindowStart, Ct));
    }

    private async Task SeedSessionAsync(DateTimeOffset startedAt, DateTimeOffset lastSeenAt)
    {
        HostSession session = HostSession.Open(startedAt);
        session.Heartbeat(lastSeenAt);
        Db.Set<HostSession>().Add(session);
        await Db.SaveChangesAsync(Ct);
    }
}
