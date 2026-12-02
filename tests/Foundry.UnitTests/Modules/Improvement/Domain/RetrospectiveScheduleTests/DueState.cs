using Foundry.Modules.Improvement.Domain.Schedule;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Improvement.Domain.RetrospectiveScheduleTests;

public sealed class DueState
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void MarkingDueAgain_KeepsTheFirstDueTime()
    {
        // Arrange
        RetrospectiveSchedule schedule = RetrospectiveSchedule.Create();
        schedule.MarkDue(Now);

        // Act
        schedule.MarkDue(Now.AddHours(1));

        // Assert
        schedule.DueSince.ShouldBe(Now);
    }

    [Fact]
    public void WaitedTimeIsNotAddedWhileNoAuditIsDue()
    {
        // Arrange
        RetrospectiveSchedule schedule = RetrospectiveSchedule.Create();

        // Act
        schedule.AddWaitedTime(TimeSpan.FromHours(1));

        // Assert
        schedule.DueRunningTime.ShouldBe(TimeSpan.Zero);
    }

    [Fact]
    public void AClockThatWentBackAddsNoWaitedTime()
    {
        // Arrange
        RetrospectiveSchedule schedule = RetrospectiveSchedule.Create();
        schedule.MarkDue(Now);
        schedule.AddWaitedTime(TimeSpan.FromHours(2));

        // Act
        schedule.AddWaitedTime(TimeSpan.FromHours(-1));

        // Assert
        schedule.DueRunningTime.ShouldBe(TimeSpan.FromHours(2));
    }

    [Fact]
    public void TheQuietWaitExpiresAfterTwentyFourHoursOfWaitedTime()
    {
        // Arrange
        RetrospectiveSchedule schedule = RetrospectiveSchedule.Create();
        schedule.MarkDue(Now);
        schedule.AddWaitedTime(TimeSpan.FromHours(24) - TimeSpan.FromTicks(1));
        bool expiredBefore = schedule.QuietWaitExpired;

        // Act
        schedule.AddWaitedTime(TimeSpan.FromTicks(1));

        // Assert
        expiredBefore.ShouldBeFalse();
        schedule.QuietWaitExpired.ShouldBeTrue();
    }

    [Fact]
    public void Reset_ClearsTheDueTimeAndTheWaitedTime()
    {
        // Arrange
        RetrospectiveSchedule schedule = RetrospectiveSchedule.Create();
        schedule.MarkDue(Now);
        schedule.AddWaitedTime(TimeSpan.FromHours(3));

        // Act
        schedule.Reset();

        // Assert
        schedule.DueSince.ShouldBeNull();
        schedule.DueRunningTime.ShouldBe(TimeSpan.Zero);
    }
}
