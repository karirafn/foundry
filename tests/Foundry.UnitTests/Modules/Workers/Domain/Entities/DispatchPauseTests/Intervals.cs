using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.ValueObjects;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Domain.Entities.DispatchPauseTests;

public sealed class Intervals
{
    private static readonly DateTimeOffset Now = new(2026, 11, 19, 7, 39, 0, TimeSpan.Zero);

    [Fact]
    public void WhenCreated_HasNoIntervals()
    {
        DispatchPause.Create().Intervals.ShouldBeEmpty();
    }

    [Fact]
    public void WhenCreated_RecordsIntervalsFromItsCreation()
    {
        // Arrange
        DateTimeOffset before = DateTimeOffset.UtcNow;

        // Act
        DispatchPause pause = DispatchPause.Create();

        // Assert
        pause.IntervalsRecordedSince.ShouldBeInRange(before, DateTimeOffset.UtcNow);
    }

    [Fact]
    public void PauseDispatch_WhenNoOperatorIntervalIsOpen_OpensOneAtTheTimeOfTheCall()
    {
        // Arrange
        DispatchPause pause = DispatchPause.Create();
        DateTimeOffset before = DateTimeOffset.UtcNow;

        // Act
        pause.PauseDispatch();

        // Assert
        DispatchPauseInterval interval = pause.Intervals.ShouldHaveSingleItem();
        interval.ShouldSatisfyAllConditions(
            () => interval.Reason.ShouldBe(DispatchPauseReason.Operator),
            () => interval.Host.ShouldBeNull(),
            () => interval.StartedAt.ShouldBeInRange(before, DateTimeOffset.UtcNow),
            () => interval.EndedAt.ShouldBeNull());
    }

    [Fact]
    public void PauseDispatch_WhenAnOperatorIntervalIsOpen_OpensNoSecond()
    {
        // Arrange
        DispatchPause pause = DispatchPause.Create();
        pause.PauseDispatch();

        // Act
        pause.PauseDispatch();

        // Assert
        pause.Intervals.ShouldHaveSingleItem();
    }

    [Fact]
    public void SetUsageLimitResetsAt_WhenNotPaused_OpensAUsageLimitInterval()
    {
        // Arrange
        DispatchPause pause = DispatchPause.Create();
        DateTimeOffset before = DateTimeOffset.UtcNow;

        // Act
        pause.SetUsageLimitResetsAt(DateTimeOffset.UtcNow.AddHours(1));

        // Assert
        DispatchPauseInterval interval = pause.Intervals.ShouldHaveSingleItem();
        interval.ShouldSatisfyAllConditions(
            () => interval.Reason.ShouldBe(DispatchPauseReason.UsageLimit),
            () => interval.Host.ShouldBeNull(),
            () => interval.StartedAt.ShouldBeInRange(before, DateTimeOffset.UtcNow),
            () => interval.EndedAt.ShouldBeNull());
    }

    [Fact]
    public void SetUsageLimitResetsAt_WhenItExtendsTheResetTime_OpensNoSecondInterval()
    {
        // Arrange
        DispatchPause pause = DispatchPause.Create();
        pause.SetUsageLimitResetsAt(DateTimeOffset.UtcNow.AddHours(1));

        // Act
        pause.SetUsageLimitResetsAt(DateTimeOffset.UtcNow.AddHours(2));

        // Assert
        pause.Intervals.ShouldHaveSingleItem();
    }

    [Fact]
    public void SetUsageLimitResetsAt_WhenTheResetTimeIsPast_OpensNoInterval()
    {
        // Arrange
        DispatchPause pause = DispatchPause.Create();

        // Act
        pause.SetUsageLimitResetsAt(DateTimeOffset.UtcNow.AddMinutes(-1));

        // Assert
        pause.Intervals.ShouldBeEmpty();
    }

    [Fact]
    public void PauseHost_WhenHostIsNotPaused_OpensAHostIntervalAtThePauseTime()
    {
        // Arrange
        DispatchPause pause = DispatchPause.Create();

        // Act
        pause.PauseHost("GitLab.com", Now);

        // Assert
        DispatchPauseInterval interval = pause.Intervals.ShouldHaveSingleItem();
        interval.ShouldSatisfyAllConditions(
            () => interval.Reason.ShouldBe(DispatchPauseReason.Host),
            () => interval.Host.ShouldBe("gitlab.com"),
            () => interval.StartedAt.ShouldBe(Now),
            () => interval.EndedAt.ShouldBeNull());
    }

    [Fact]
    public void PauseHost_WhenHostIsAlreadyPaused_OpensNoSecondInterval()
    {
        // Arrange
        DispatchPause pause = DispatchPause.Create();
        pause.PauseHost("gitlab.com", Now);

        // Act
        pause.PauseHost("gitlab.com", Now.AddMinutes(1));

        // Assert
        pause.Intervals.ShouldHaveSingleItem();
    }

    [Fact]
    public void PauseHost_ForTwoHosts_OpensAnIntervalForEach()
    {
        // Arrange
        DispatchPause pause = DispatchPause.Create();
        pause.PauseHost("gitlab.com", Now);

        // Act
        pause.PauseHost("github.com", Now.AddMinutes(1));

        // Assert
        pause.Intervals.Select(i => i.Host).ShouldBe(["gitlab.com", "github.com"], ignoreOrder: true);
    }

    [Fact]
    public void PausePackageProxy_WhenNotPaused_OpensAPackageProxyIntervalAtThePauseTime()
    {
        // Arrange
        DispatchPause pause = DispatchPause.Create();

        // Act
        pause.PausePackageProxy(Now);

        // Assert
        DispatchPauseInterval interval = pause.Intervals.ShouldHaveSingleItem();
        interval.ShouldSatisfyAllConditions(
            () => interval.Reason.ShouldBe(DispatchPauseReason.PackageProxy),
            () => interval.Host.ShouldBeNull(),
            () => interval.StartedAt.ShouldBe(Now),
            () => interval.EndedAt.ShouldBeNull());
    }

    [Fact]
    public void PausePackageProxy_WhenAlreadyPaused_OpensNoSecondInterval()
    {
        // Arrange
        DispatchPause pause = DispatchPause.Create();
        pause.PausePackageProxy(Now);

        // Act
        pause.PausePackageProxy(Now.AddMinutes(1));

        // Assert
        pause.Intervals.ShouldHaveSingleItem();
    }

    [Fact]
    public void ClearHostPause_ClosesOnlyThatHostsInterval()
    {
        // Arrange
        DispatchPause pause = DispatchPause.Create();
        pause.PauseHost("gitlab.com", Now);
        pause.PauseHost("github.com", Now);
        DateTimeOffset before = DateTimeOffset.UtcNow;

        // Act
        pause.ClearHostPause("GITLAB.com");

        // Assert
        DispatchPauseInterval gitlab = pause.Intervals.Single(i => i.Host == "gitlab.com");
        DispatchPauseInterval github = pause.Intervals.Single(i => i.Host == "github.com");
        pause.ShouldSatisfyAllConditions(
            () => gitlab.EndedAt.ShouldNotBeNull().ShouldBeInRange(before, DateTimeOffset.UtcNow),
            () => github.EndedAt.ShouldBeNull());
    }

    [Fact]
    public void PauseHost_AfterItsPauseWasCleared_OpensANewInterval()
    {
        // Arrange
        DispatchPause pause = DispatchPause.Create();
        pause.PauseHost("gitlab.com", Now);
        pause.ClearHostPause("gitlab.com");

        // Act
        pause.PauseHost("gitlab.com", DateTimeOffset.UtcNow);

        // Assert
        pause.Intervals.Count(i => i.EndedAt is null).ShouldBe(1);
        pause.Intervals.Count.ShouldBe(2);
    }

    [Fact]
    public void ClearPackageProxyPause_ClosesThePackageProxyInterval()
    {
        // Arrange
        DispatchPause pause = DispatchPause.Create();
        pause.PausePackageProxy(Now);
        pause.PauseHost("gitlab.com", Now);

        // Act
        pause.ClearPackageProxyPause();

        // Assert
        pause.Intervals.Where(i => i.EndedAt is not null).Select(i => i.Reason)
            .ShouldBe([DispatchPauseReason.PackageProxy]);
    }

    [Fact]
    public void ClearUsageLimitPause_ClosesTheUsageLimitIntervalAndLeavesTheOperatorOneOpen()
    {
        // Arrange
        DispatchPause pause = DispatchPause.Create();
        pause.PauseDispatch();
        pause.SetUsageLimitResetsAt(DateTimeOffset.UtcNow.AddHours(1));

        // Act
        pause.ClearUsageLimitPause();

        // Assert
        pause.Intervals.Where(i => i.EndedAt is not null).Select(i => i.Reason)
            .ShouldBe([DispatchPauseReason.UsageLimit]);
    }

    [Fact]
    public void ClearUsageLimitPause_WhenNoIntervalIsOpen_ChangesNoInterval()
    {
        // Arrange
        DispatchPause pause = DispatchPause.Create();

        // Act
        pause.ClearUsageLimitPause();

        // Assert
        pause.Intervals.ShouldBeEmpty();
    }

    [Fact]
    public void ResumeAllDispatch_ClosesEveryOpenIntervalAtTheSameInstant()
    {
        // Arrange
        DispatchPause pause = DispatchPause.Create();
        pause.PauseDispatch();
        pause.SetUsageLimitResetsAt(DateTimeOffset.UtcNow.AddHours(1));
        pause.PauseHost("gitlab.com", Now);
        pause.PauseHost("github.com", Now);
        pause.PausePackageProxy(Now);
        DateTimeOffset before = DateTimeOffset.UtcNow;

        // Act
        pause.ResumeAllDispatch();

        // Assert
        DateTimeOffset?[] endedAt = [.. pause.Intervals.Select(i => i.EndedAt).Distinct()];
        endedAt.ShouldHaveSingleItem().ShouldNotBeNull().ShouldBeInRange(before, DateTimeOffset.UtcNow);
        pause.Intervals.Count.ShouldBe(5);
    }

    [Fact]
    public void ResumeAllDispatch_KeepsTheEndOfAnIntervalClosedEarlier()
    {
        // Arrange
        DispatchPause pause = DispatchPause.Create();
        pause.PauseHost("gitlab.com", Now);
        pause.ClearHostPause("gitlab.com");
        DateTimeOffset? closedAt = pause.Intervals.Single().EndedAt;
        pause.PausePackageProxy(DateTimeOffset.UtcNow);

        // Act
        pause.ResumeAllDispatch();

        // Assert
        pause.Intervals.Single(i => i.Reason == DispatchPauseReason.Host).EndedAt.ShouldBe(closedAt);
    }
}
