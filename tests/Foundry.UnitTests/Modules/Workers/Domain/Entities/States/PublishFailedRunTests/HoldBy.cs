using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.UnitTests.Modules.Workers.Domain.Entities.States.PublishingRunTests;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Domain.Entities.States.PublishFailedRunTests;

public sealed class HoldBy
{
    private static readonly DateTimeOffset FailedAt = PublishingRunFixture.ExitedAt;

    [Fact]
    public void ARetryingPublish_StoresTheCauseItIsHeldBy()
    {
        // Arrange
        PublishFailedRun failed = PublishingRunFixture.Publishing().FailPublish("timed out", transient: true, FailedAt);

        // Act
        bool changed = failed.HoldBy(PublishHeldBy.WriteAccessDenied);

        // Assert
        failed.ShouldSatisfyAllConditions(
            () => changed.ShouldBeTrue(),
            () => failed.PublishHeldBy.ShouldBe(PublishHeldBy.WriteAccessDenied),
            () => failed.FailedPublishAttempts.ShouldBe(1));
    }

    [Fact]
    public void TheSameCauseAgain_ChangesNothing()
    {
        // Arrange
        PublishFailedRun held = PublishingRunFixture.Publishing().Hold(PublishHeldBy.TokenUnusable, FailedAt);

        // Act
        bool changed = held.HoldBy(PublishHeldBy.TokenUnusable);

        // Assert
        changed.ShouldBeFalse();
    }

    [Fact]
    public void ANewCause_ReplacesTheStoredOne()
    {
        // Arrange
        PublishFailedRun held = PublishingRunFixture.Publishing().Hold(PublishHeldBy.HostPaused, FailedAt);

        // Act
        bool changed = held.HoldBy(PublishHeldBy.TokenUnusable);

        // Assert
        held.ShouldSatisfyAllConditions(
            () => changed.ShouldBeTrue(),
            () => held.PublishHeldBy.ShouldBe(PublishHeldBy.TokenUnusable));
    }

    [Fact]
    public void AnExhaustedPublish_IsNeverHeld()
    {
        // Arrange
        PublishFailedRun exhausted = PublishingRunFixture.Publishing().FailPublish("refused", transient: false, FailedAt);

        // Act / Assert
        Should.Throw<InvalidOperationException>(() => exhausted.HoldBy(PublishHeldBy.HostPaused));
    }
}
