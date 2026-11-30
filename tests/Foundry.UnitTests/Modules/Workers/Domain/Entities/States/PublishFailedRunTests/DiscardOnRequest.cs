using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.UnitTests.Modules.Workers.Domain.Entities.States.PublishingRunTests;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Domain.Entities.States.PublishFailedRunTests;

public sealed class DiscardOnRequest
{
    [Fact]
    public void AnExhaustedPublish_IsDiscardedByAnOperator()
    {
        // Arrange
        PublishFailedRun failed = PublishingRunFixture.Publishing()
            .FailPublish("refused", transient: false, PublishingRunFixture.ExitedAt);

        // Act
        FailedRun discarded = failed.DiscardOnRequest();

        // Assert
        discarded.Reason.CategoryToken.ShouldBe(FailureCategory.RunDiscardedToken);
    }

    [Fact]
    public void APublishStillRetrying_CannotBeDiscardedByAnOperator()
    {
        // Arrange
        PublishFailedRun failed = PublishingRunFixture.Publishing()
            .FailPublish("timed out", transient: true, PublishingRunFixture.ExitedAt);

        // Act / Assert
        Should.Throw<InvalidOperationException>(() => failed.DiscardOnRequest());
    }

    [Fact]
    public void AHeldPublish_IsDiscardedByAnOperator()
    {
        // Arrange
        PublishFailedRun held = PublishingRunFixture.Publishing()
            .Hold(PublishHeldBy.TokenUnusable, PublishingRunFixture.ExitedAt);

        // Act
        FailedRun discarded = held.DiscardOnRequest();

        // Assert
        discarded.Reason.CategoryToken.ShouldBe(FailureCategory.RunDiscardedToken);
    }
}
