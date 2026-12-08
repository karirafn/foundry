using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.ValueObjects;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Domain.Entities.DispatchPauseIntervalTests;

public sealed class Open
{
    private static readonly DateTimeOffset At = new(2026, 11, 19, 7, 39, 0, TimeSpan.Zero);

    [Fact]
    public void OpenHost_WithABlankHost_Throws()
    {
        Should.Throw<ArgumentException>(() => DispatchPauseInterval.OpenHost(" ", At));
    }

    [Fact]
    public void OpenHost_StoresTheHostTrimmedAndLowerCase()
    {
        // Act
        DispatchPauseInterval interval = DispatchPauseInterval.OpenHost(" GitLab.com ", At);

        // Assert
        interval.Host.ShouldBe("gitlab.com");
    }

    [Fact]
    public void EachOpen_GivesANewId()
    {
        DispatchPauseInterval.OpenUsageLimit(At).Id.ShouldNotBe(DispatchPauseInterval.OpenUsageLimit(At).Id);
    }

    [Fact]
    public void OpenUsageLimit_HasTheUsageLimitReasonAndNoHost()
    {
        // Act
        DispatchPauseInterval interval = DispatchPauseInterval.OpenUsageLimit(At);

        // Assert
        interval.ShouldSatisfyAllConditions(
            () => interval.Reason.ShouldBe(DispatchPauseReason.UsageLimit),
            () => interval.Host.ShouldBeNull(),
            () => interval.StartedAt.ShouldBe(At),
            () => interval.EndedAt.ShouldBeNull());
    }
}
