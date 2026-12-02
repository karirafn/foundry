using Foundry.Modules.Improvement.Domain.Audits;
using Foundry.Modules.Improvement.Domain.Schedule;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Modules.Improvement.Scheduling;

public sealed class RetrospectiveSchedulerTicks : RetrospectiveScheduleHost
{
    private static readonly TimeSpan Tick = TimeSpan.FromMinutes(15);

    [Fact]
    public async Task WithoutAPreviousAudit_AFirstDeploymentWithManyFinishedIssuesStartsAnAuditAtOnce()
    {
        // Arrange
        await FinishIssuesAsync(273, Start.AddDays(-100));

        // Act
        await TickAsync();

        // Assert
        Audit audit = (await AuditsAsync()).ShouldHaveSingleItem();
        audit.StartedAt.ShouldBe(Start);
    }

    [Fact]
    public async Task WithoutAPreviousAudit_FewerThanTwentyFinishedIssuesStartNothing()
    {
        // Arrange
        await FinishIssuesAsync(19, Start.AddDays(-1));

        // Act
        await TickAsync();

        // Assert
        (await AuditsAsync()).ShouldBeEmpty();
        (await ScheduleAsync())!.DueSince.ShouldBeNull();
    }

    [Fact]
    public async Task SevenDaysAfterTheLastAudit_TooFewIssuesSinceSkipItAndTheCountCarriesOver()
    {
        // Arrange
        await FinishIssuesAsync(20, Start.AddDays(-1));
        await TickAsync();
        await CompleteRunningAuditsAsync();
        Clock.Advance(TimeSpan.FromDays(7));
        await FinishIssuesAsync(19, Clock.GetUtcNow().AddDays(-1));
        await TickAsync();
        (await AuditsAsync()).Count.ShouldBe(1);
        Clock.Advance(TimeSpan.FromDays(1));
        await FinishIssuesAsync(1, Clock.GetUtcNow().AddHours(-1));

        // Act
        await TickAsync();

        // Assert
        (await AuditsAsync()).Count.ShouldBe(2);
    }

    [Fact]
    public async Task UnderSevenDaysAfterTheLastAudit_StartsNothing()
    {
        // Arrange
        await FinishIssuesAsync(20, Start.AddDays(-1));
        await TickAsync();
        await CompleteRunningAuditsAsync();
        await FinishIssuesAsync(40, Start.AddHours(1));
        Clock.Advance(TimeSpan.FromDays(7) - Tick);

        // Act
        await TickAsync();

        // Assert
        (await AuditsAsync()).Count.ShouldBe(1);
    }

    [Fact]
    public async Task WhileTheQueueHasACandidate_TheDueAuditWaits()
    {
        // Arrange
        await FinishIssuesAsync(20, Start.AddDays(-1));
        Queue.HasCandidate = true;

        // Act
        await TickAsync();
        Clock.Advance(Tick);
        await TickAsync();

        // Assert
        (await AuditsAsync()).ShouldBeEmpty();
        RetrospectiveSchedule schedule = (await ScheduleAsync()).ShouldNotBeNull();
        schedule.DueSince.ShouldBe(Start);
        schedule.DueRunningTime.ShouldBe(Tick);
    }

    [Fact]
    public async Task WhenTheQueueTurnsQuiet_TheWaitingAuditStartsAndItsDueStateClears()
    {
        // Arrange
        await FinishIssuesAsync(20, Start.AddDays(-1));
        Queue.HasCandidate = true;
        await TickAsync();
        Queue.HasCandidate = false;
        Clock.Advance(Tick);

        // Act
        await TickAsync();

        // Assert
        (await AuditsAsync()).ShouldHaveSingleItem();
        RetrospectiveSchedule schedule = (await ScheduleAsync()).ShouldNotBeNull();
        schedule.DueSince.ShouldBeNull();
        schedule.DueRunningTime.ShouldBe(TimeSpan.Zero);
    }

    [Fact]
    public async Task AfterTwentyFourHoursOfRunningTimeWithoutAQuietMoment_TheAuditStartsAnyway()
    {
        // Arrange
        await FinishIssuesAsync(20, Start.AddDays(-1));
        Queue.HasCandidate = true;
        await TickAsync();
        Clock.Advance(TimeSpan.FromHours(24) - Tick);
        await TickAsync();
        (await AuditsAsync()).ShouldBeEmpty();
        Clock.Advance(Tick);

        // Act
        await TickAsync();

        // Assert
        (await AuditsAsync()).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task TimeWhileFoundryIsStoppedDoesNotCountAndTheWaitResumesAfterAStart()
    {
        // Arrange
        await FinishIssuesAsync(20, Start.AddDays(-1));
        Queue.HasCandidate = true;
        await TickAsync();
        Clock.Advance(TimeSpan.FromHours(23));
        await TickAsync();
        Restart();
        Clock.Advance(TimeSpan.FromDays(3));
        await TickAsync();
        (await AuditsAsync()).ShouldBeEmpty();
        (await ScheduleAsync())!.DueRunningTime.ShouldBe(TimeSpan.FromHours(23));
        Clock.Advance(TimeSpan.FromHours(1));

        // Act
        await TickAsync();

        // Assert
        (await AuditsAsync()).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task AfterTwoWeeksStopped_ExactlyOneAuditStarts()
    {
        // Arrange
        await FinishIssuesAsync(20, Start.AddDays(-1));
        await TickAsync();
        await CompleteRunningAuditsAsync();
        await FinishIssuesAsync(50, Start.AddDays(1));
        Restart();
        Clock.Advance(TimeSpan.FromDays(14));

        // Act
        await TickAsync();
        Clock.Advance(Tick);
        await TickAsync();

        // Assert
        List<Audit> audits = await AuditsAsync();
        audits.Count.ShouldBe(2);
        audits.Count(a => a.IsRunning).ShouldBe(1);
    }

    [Fact]
    public async Task WhileAnAuditRuns_NoSecondOneStartsAndNoWaitIsCounted()
    {
        // Arrange
        await FinishIssuesAsync(20, Start.AddDays(-1));
        await TickAsync();
        Clock.Advance(TimeSpan.FromDays(8));
        await FinishIssuesAsync(20, Clock.GetUtcNow().AddHours(-1));

        // Act
        await TickAsync();

        // Assert
        (await AuditsAsync()).ShouldHaveSingleItem().IsRunning.ShouldBeTrue();
    }

    [Fact]
    public async Task WhileTheSwitchIsOff_NothingStartsAndTheDueStateIsKeptForOneOverdueAudit()
    {
        // Arrange
        await FinishIssuesAsync(20, Start.AddDays(-1));
        await SetSelfImprovementAsync(false);
        await TickAsync();
        Clock.Advance(TimeSpan.FromDays(2));
        await TickAsync();
        (await AuditsAsync()).ShouldBeEmpty();
        RetrospectiveSchedule offSchedule = (await ScheduleAsync()).ShouldNotBeNull();
        offSchedule.DueSince.ShouldBe(Start);
        offSchedule.DueRunningTime.ShouldBe(TimeSpan.Zero);
        await SetSelfImprovementAsync(true);
        Clock.Advance(Tick);

        // Act
        await TickAsync();
        Clock.Advance(Tick);
        await TickAsync();

        // Assert
        (await AuditsAsync()).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task AnAuditRunNow_ClearsTheDueState()
    {
        // Arrange
        await FinishIssuesAsync(20, Start.AddDays(-1));
        Queue.HasCandidate = true;
        await TickAsync();
        Clock.Advance(Tick);
        await TickAsync();

        // Act
        (await Client.PostAsync(new Uri("/api/retrospective/run", UriKind.Relative), content: null, Ct)).EnsureSuccessStatusCode();

        // Assert
        RetrospectiveSchedule schedule = (await ScheduleAsync()).ShouldNotBeNull();
        schedule.DueSince.ShouldBeNull();
        schedule.DueRunningTime.ShouldBe(TimeSpan.Zero);
    }
}
