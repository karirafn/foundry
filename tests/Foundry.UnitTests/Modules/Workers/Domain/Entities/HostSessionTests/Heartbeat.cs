using Foundry.Modules.Workers.Domain.Entities;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Domain.Entities.HostSessionTests;

public sealed class Heartbeat
{
    private static readonly DateTimeOffset StartedAt = new(2026, 12, 11, 8, 2, 0, TimeSpan.Zero);

    [Fact]
    public void WhenAtIsAfterTheStart_MovesLastSeenAt()
    {
        // Arrange
        HostSession session = HostSession.Open(StartedAt);

        // Act
        session.Heartbeat(StartedAt.AddMinutes(1));

        // Assert
        session.LastSeenAt.ShouldBe(StartedAt.AddMinutes(1));
    }

    [Fact]
    public void WhenAtIsBeforeTheStart_Throws()
    {
        // Arrange
        HostSession session = HostSession.Open(StartedAt);

        // Act & Assert
        Should.Throw<ArgumentOutOfRangeException>(() => session.Heartbeat(StartedAt.AddTicks(-1)));
    }
}
