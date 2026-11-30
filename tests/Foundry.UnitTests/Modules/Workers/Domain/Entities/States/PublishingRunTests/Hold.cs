using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Domain.Entities.States.PublishingRunTests;

public sealed class Hold
{
    private static readonly DateTimeOffset Now = PublishingRunFixture.ExitedAt.AddMinutes(3);

    [Fact]
    public void AHeldPublish_KeepsItsAttemptsAndIsDueAtOnce()
    {
        // Arrange
        PublishingRun publishing = PublishingRunFixture.Publishing()
            .FailPublish("timed out", transient: true, PublishingRunFixture.ExitedAt)
            .RetryPublish(Now);

        // Act
        PublishFailedRun held = publishing.Hold(PublishHeldBy.HostPaused, Now);

        // Assert
        held.ShouldSatisfyAllConditions(
            () => held.FailedPublishAttempts.ShouldBe(1),
            () => held.NextPublishAttemptAt.ShouldBe(Now),
            () => held.PublishFailedAt.ShouldBe(Now),
            () => held.IsExhausted.ShouldBeFalse(),
            () => held.PublishHeldBy.ShouldBe(PublishHeldBy.HostPaused));
    }

    [Theory]
    [InlineData(PublishHeldBy.HostPaused, "Held before publishing: host paused")]
    [InlineData(PublishHeldBy.TokenUnusable, "Held before publishing: token unusable")]
    [InlineData(PublishHeldBy.WriteAccessRefused, "Held before publishing: write access refused")]
    [InlineData(PublishHeldBy.WriteAccessDenied, "Held before publishing: write access denied")]
    public void AHeldPublish_NamesItsCauseAsTheFailureReason(PublishHeldBy cause, string expected)
    {
        // Act
        PublishFailedRun held = PublishingRunFixture.Publishing().Hold(cause, Now);

        // Assert
        held.PublishFailureReason.ShouldBe(expected);
    }

    [Fact]
    public void AHeldPublish_IsRetriedWithoutSpendingAnAttempt()
    {
        // Arrange
        PublishFailedRun held = PublishingRunFixture.Publishing().Hold(PublishHeldBy.TokenUnusable, Now);

        // Act
        PublishingRun released = held.RetryPublish(Now);

        // Assert
        released.FailedPublishAttempts.ShouldBe(0);
    }

    [Fact]
    public void AHeldPublish_CannotBeRetriedByAnOperator()
    {
        // Arrange
        PublishFailedRun held = PublishingRunFixture.Publishing().Hold(PublishHeldBy.TokenUnusable, Now);

        // Act / Assert
        Should.Throw<InvalidOperationException>(() => held.RequestRetry());
    }
}
