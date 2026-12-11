using Foundry.Modules.Workers.Domain.Entities;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Domain.Entities.HostSessionTests;

public sealed class Open
{
    private static readonly DateTimeOffset At = new(2026, 12, 11, 8, 2, 0, TimeSpan.Zero);

    [Fact]
    public void StartsAndIsLastSeenAtTheGivenTime()
    {
        // Act
        HostSession session = HostSession.Open(At);

        // Assert
        (session.StartedAt, session.LastSeenAt).ShouldBe((At, At));
    }
}
