using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Testing;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Domain.Entities.IssueTests;

public sealed class GateRevertedPaths
{
    [Fact]
    public void ANewIssue_HasNoGateRevertedPaths()
    {
        // Act
        InProgressIssue inProgress = new IssueBuilder().InProgress();

        // Assert
        inProgress.GateRevertedPaths.ShouldBeEmpty();
    }

    [Fact]
    public void RecordingPathsTwice_KeepsEachPathOnceComparedOrdinally()
    {
        // Arrange
        InProgressIssue inProgress = new IssueBuilder().InProgress();

        // Act
        inProgress.RecordGateRevertedPaths(["a.bin", "b.bin", "a.bin"]);
        inProgress.RecordGateRevertedPaths(["b.bin", "B.bin"]);

        // Assert
        inProgress.GateRevertedPaths.ShouldBe(["a.bin", "b.bin", "B.bin"]);
    }

    [Fact]
    public void RecordedPaths_CarryThroughEveryLaterState()
    {
        // Act
        ReviewIssue review = new IssueBuilder().WithGateRevertedPaths(["a.bin"]).Review();

        // Assert
        review.GateRevertedPaths.ShouldBe(["a.bin"]);
    }

    [Fact]
    public void APersonsPushInReview_ClearsTheGateRevertedPaths()
    {
        // Arrange
        ReviewIssue review = new IssueBuilder().WithGateRevertedPaths(["a.bin"]).Review();

        // Act
        ChecksPendingIssue checksPending = review.RecheckAfterHeadMoved(DateTimeOffset.UtcNow);

        // Assert
        checksPending.GateRevertedPaths.ShouldBeEmpty();
    }

    [Fact]
    public void APersonsReviewFeedback_ClearsTheGateRevertedPaths()
    {
        // Arrange
        ReviewIssue review = new IssueBuilder().WithGateRevertedPaths(["a.bin"]).Review();

        // Act
        RevisionQueuedIssue revision = review.Revise([new ReviewComment("Commit the font by hand.")], DateTimeOffset.UtcNow);

        // Assert
        revision.GateRevertedPaths.ShouldBeEmpty();
    }
}
