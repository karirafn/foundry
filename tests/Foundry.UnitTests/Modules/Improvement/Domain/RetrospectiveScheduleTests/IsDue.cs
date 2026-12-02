using Foundry.Modules.Improvement.Domain.Schedule;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Improvement.Domain.RetrospectiveScheduleTests;

public sealed class IsDue
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 10, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(19, false)]
    [InlineData(20, true)]
    [InlineData(273, true)]
    public void WithoutAPreviousAudit_IsDueOnceEnoughIssuesFinished(int finished, bool expected) =>
        RetrospectiveScheduleRules.IsDue(lastAuditAt: null, finished, Now).ShouldBe(expected);

    [Fact]
    public void WithAPreviousAuditSevenDaysAgoAndEnoughFinishedIssues_IsDue() =>
        RetrospectiveScheduleRules.IsDue(Now.AddDays(-7), 20, Now).ShouldBeTrue();

    [Fact]
    public void WithAPreviousAuditUnderSevenDaysAgo_IsNotDue() =>
        RetrospectiveScheduleRules.IsDue(Now.AddDays(-7).AddTicks(1), 500, Now).ShouldBeFalse();

    [Fact]
    public void WithAPreviousAuditSevenDaysAgoButTooFewFinishedIssues_IsNotDue() =>
        RetrospectiveScheduleRules.IsDue(Now.AddDays(-30), 19, Now).ShouldBeFalse();

    [Fact]
    public void TheNextDueTimeIsSevenDaysAfterThePreviousAuditStarted() =>
        RetrospectiveScheduleRules.NextDueAt(Now).ShouldBe(Now.AddDays(7));

    [Fact]
    public void WithoutAPreviousAudit_ThereIsNoNextDueTime() =>
        RetrospectiveScheduleRules.NextDueAt(null).ShouldBeNull();
}
