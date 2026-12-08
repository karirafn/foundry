using Foundry.Modules.Workers.Domain.Entities;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Domain.Entities.DispatchPauseIntervalTests;

public sealed class Close
{
    private static readonly DateTimeOffset StartedAt = new(2026, 11, 19, 7, 39, 0, TimeSpan.Zero);

    [Fact]
    public void WhenAtIsAfterTheStart_SetsTheEnd()
    {
        // Arrange
        DispatchPauseInterval interval = DispatchPauseInterval.OpenOperator(StartedAt);

        // Act
        interval.Close(StartedAt.AddMinutes(5));

        // Assert
        interval.EndedAt.ShouldBe(StartedAt.AddMinutes(5));
    }

    [Fact]
    public void WhenAtIsBeforeTheStart_Throws()
    {
        // Arrange
        DispatchPauseInterval interval = DispatchPauseInterval.OpenOperator(StartedAt);

        // Act & Assert
        Should.Throw<ArgumentOutOfRangeException>(() => interval.Close(StartedAt.AddTicks(-1)));
    }
}
