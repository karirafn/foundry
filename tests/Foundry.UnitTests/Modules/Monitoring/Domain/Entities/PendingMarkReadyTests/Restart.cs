using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.Entities;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Domain.Entities.PendingMarkReadyTests;

public sealed class Restart
{
    private static readonly DateTimeOffset EnteredAt = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void StartsTheNewEpisodeWithNoFailuresBackoffOrResolution()
    {
        // Arrange
        PendingMarkReady sut = PendingMarkReady.Start(MonitoredRepositoryId.New(), 42, EnteredAt);
        sut.RecordTransientFailure(EnteredAt.AddSeconds(1));
        sut.MarkResolved(EnteredAt.AddSeconds(2));
        DateTimeOffset reEnteredAt = EnteredAt.AddMinutes(10);

        // Act
        sut.Restart(reEnteredAt);

        // Assert
        sut.ShouldSatisfyAllConditions(
            () => sut.IsForEpisode(reEnteredAt).ShouldBeTrue(),
            () => sut.IsForEpisode(EnteredAt).ShouldBeFalse(),
            () => sut.TransientFailures.ShouldBe(0),
            () => sut.NextAttemptAt.ShouldBeNull(),
            () => sut.IsResolved.ShouldBeFalse());
    }
}
