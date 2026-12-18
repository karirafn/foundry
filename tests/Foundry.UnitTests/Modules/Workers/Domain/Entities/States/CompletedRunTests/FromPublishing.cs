using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.UnitTests.Modules.Workers.Domain.Entities.States.PublishingRunTests;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Domain.Entities.States.CompletedRunTests;

public sealed class FromPublishing
{
    [Fact]
    public void TheDescriptionDraft_IsKeptOnTheCompletedRun()
    {
        // Arrange
        PublishingRun publishing = PublishingRunFixture.Publishing();
        publishing.RecordPublished(new PublishResult.NothingToPublish(), PublishingRunFixture.ExitedAt.AddMinutes(1));

        // Act
        CompletedRun completed = publishing.Complete(0, PublishingRunFixture.Branch, pullRequestUrl: null);

        // Assert
        completed.PullRequestDescriptionDraft.ShouldNotBeNull();
        completed.PullRequestDescriptionDraft.ShouldBe(publishing.PullRequestDescriptionDraft);
    }
}
