using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.UnitTests.Modules.Workers.Domain.Entities.States.PublishingRunTests;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Domain.Entities.States.FailedRunTests;

public sealed class FromUnpublished
{
    [Fact]
    public void TheDescriptionDraft_IsKeptOnTheFailedRun()
    {
        // Arrange
        PublishingRun publishing = PublishingRunFixture.Publishing();

        // Act
        FailedRun failed = publishing.Fail(new FailureReason.ContainerError("provider down"), PublishingRunFixture.Branch);

        // Assert
        failed.PullRequestDescriptionDraft.ShouldNotBeNull();
        failed.PullRequestDescriptionDraft.ShouldBe(publishing.PullRequestDescriptionDraft);
    }
}
