using Foundry.Modules.Improvement.Contracts.Events;
using Foundry.Modules.Improvement.Domain.Postmortems;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Improvement.Domain.PostmortemTests;

public sealed class Lifecycle
{
    private static readonly DateTimeOffset FinishedAt = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid IssueId = Guid.NewGuid();
    private static readonly Guid RunId = Guid.NewGuid();

    internal static Postmortem Requested()
    {
        Postmortem postmortem = Postmortem.Request(PostmortemId.New(), IssueId, Guid.NewGuid(), FinishedAt);
        postmortem.ClearIntegrationEvents();
        return postmortem;
    }

    private static Postmortem Claimed()
    {
        Postmortem postmortem = Requested();
        postmortem.Claim(RunId);
        postmortem.ClearIntegrationEvents();
        return postmortem;
    }

    private static Postmortem Running()
    {
        Postmortem postmortem = Claimed();
        postmortem.Start(RunId);
        postmortem.ClearIntegrationEvents();
        return postmortem;
    }

    private static Postmortem Completed()
    {
        Postmortem postmortem = Running();
        postmortem.Complete(RunId);
        postmortem.ClearIntegrationEvents();
        return postmortem;
    }

    private static Postmortem Failed()
    {
        Postmortem postmortem = Running();
        postmortem.Fail(RunId, "timed_out");
        postmortem.ClearIntegrationEvents();
        return postmortem;
    }

    private static Postmortem Skipped()
    {
        Postmortem postmortem = Postmortem.Skip(PostmortemId.New(), IssueId, Guid.NewGuid(), FinishedAt, PostmortemSkippedReason.NoFriction);
        postmortem.ClearIntegrationEvents();
        return postmortem;
    }

    public static TheoryData<string> EndedRecords => ["completed", "failed", "skipped"];

    private static Postmortem Ended(string kind) => kind switch
    {
        "completed" => Completed(),
        "failed" => Failed(),
        _ => Skipped(),
    };

    [Fact]
    public void WhenRequested_IsRequestedWithNoRunAndRaisesTheChange()
    {
        // Arrange
        Guid transitionId = Guid.NewGuid();

        // Act
        Postmortem postmortem = Postmortem.Request(PostmortemId.New(), IssueId, transitionId, FinishedAt);

        // Assert
        PostmortemStatusChanged changed = postmortem.IntegrationEvents.ShouldHaveSingleItem().ShouldBeOfType<PostmortemStatusChanged>();
        postmortem.ShouldSatisfyAllConditions(
            () => postmortem.Status.ShouldBe(PostmortemStatus.Requested),
            () => postmortem.TransitionId.ShouldBe(transitionId),
            () => postmortem.WorkerRunId.ShouldBeNull(),
            () => postmortem.HasEnded.ShouldBeFalse(),
            () => changed.ShouldBe(new PostmortemStatusChanged(IssueId, "requested", FinishedAt)));
    }

    [Fact]
    public void WhenSkipped_HasEndedWithItsReasonAndRaisesTheChange()
    {
        // Act
        Postmortem postmortem = Postmortem.Skip(PostmortemId.New(), IssueId, Guid.NewGuid(), FinishedAt, PostmortemSkippedReason.SwitchedOff);

        // Assert
        postmortem.ShouldSatisfyAllConditions(
            () => postmortem.Status.ShouldBe(PostmortemStatus.Skipped),
            () => postmortem.SkippedReason.ShouldBe(PostmortemSkippedReason.SwitchedOff),
            () => postmortem.HasEnded.ShouldBeTrue(),
            () => postmortem.IntegrationEvents.ShouldHaveSingleItem()
                .ShouldBe(new PostmortemStatusChanged(IssueId, "skipped", FinishedAt)));
    }

    [Fact]
    public void WhenClaimed_RecordsTheRunAndRaisesTheChange()
    {
        // Arrange
        Postmortem postmortem = Requested();

        // Act
        bool claimed = postmortem.Claim(RunId);

        // Assert
        postmortem.ShouldSatisfyAllConditions(
            () => claimed.ShouldBeTrue(),
            () => postmortem.Status.ShouldBe(PostmortemStatus.Claimed),
            () => postmortem.WorkerRunId.ShouldBe(RunId),
            () => postmortem.IntegrationEvents.ShouldHaveSingleItem()
                .ShouldBe(new PostmortemStatusChanged(IssueId, "claimed", FinishedAt)));
    }

    [Fact]
    public void WhenClaimedAgain_ReturnsFalseAndChangesNothing()
    {
        // Arrange
        Postmortem postmortem = Claimed();

        // Act
        bool claimed = postmortem.Claim(Guid.NewGuid());

        // Assert
        postmortem.ShouldSatisfyAllConditions(
            () => claimed.ShouldBeFalse(),
            () => postmortem.WorkerRunId.ShouldBe(RunId),
            () => postmortem.IntegrationEvents.ShouldBeEmpty());
    }

    [Fact]
    public void WhenClaimedAfterItStarted_ReturnsFalseAndStaysRunning()
    {
        // Arrange
        Postmortem postmortem = Running();

        // Act
        bool claimed = postmortem.Claim(RunId);

        // Assert
        postmortem.ShouldSatisfyAllConditions(
            () => claimed.ShouldBeFalse(),
            () => postmortem.Status.ShouldBe(PostmortemStatus.Running),
            () => postmortem.IntegrationEvents.ShouldBeEmpty());
    }

    [Fact]
    public void WhenStarted_IsRunningAndRaisesTheChange()
    {
        // Arrange
        Postmortem postmortem = Claimed();

        // Act
        bool started = postmortem.Start(RunId);

        // Assert
        postmortem.ShouldSatisfyAllConditions(
            () => started.ShouldBeTrue(),
            () => postmortem.Status.ShouldBe(PostmortemStatus.Running),
            () => postmortem.IntegrationEvents.ShouldHaveSingleItem()
                .ShouldBe(new PostmortemStatusChanged(IssueId, "running", FinishedAt)));
    }

    [Fact]
    public void WhenStartedBeforeItsClaimArrived_IsRunningWithTheRun()
    {
        // Arrange
        Postmortem postmortem = Requested();

        // Act
        bool started = postmortem.Start(RunId);

        // Assert
        postmortem.ShouldSatisfyAllConditions(
            () => started.ShouldBeTrue(),
            () => postmortem.Status.ShouldBe(PostmortemStatus.Running),
            () => postmortem.WorkerRunId.ShouldBe(RunId));
    }

    [Fact]
    public void WhenStartedAgain_ReturnsFalseAndChangesNothing()
    {
        // Arrange
        Postmortem postmortem = Running();

        // Act
        bool started = postmortem.Start(RunId);

        // Assert
        postmortem.ShouldSatisfyAllConditions(
            () => started.ShouldBeFalse(),
            () => postmortem.IntegrationEvents.ShouldBeEmpty());
    }

    [Fact]
    public void WhenCompleted_HasEndedAndRaisesTheChange()
    {
        // Arrange
        Postmortem postmortem = Running();

        // Act
        bool completed = postmortem.Complete(RunId);

        // Assert
        postmortem.ShouldSatisfyAllConditions(
            () => completed.ShouldBeTrue(),
            () => postmortem.Status.ShouldBe(PostmortemStatus.Completed),
            () => postmortem.HasEnded.ShouldBeTrue(),
            () => postmortem.IntegrationEvents.ShouldHaveSingleItem()
                .ShouldBe(new PostmortemStatusChanged(IssueId, "completed", FinishedAt)));
    }

    [Fact]
    public void WhenCompletedWithNoEarlierRunEvent_RecordsTheRun()
    {
        // Arrange
        Postmortem postmortem = Requested();

        // Act
        bool completed = postmortem.Complete(RunId);

        // Assert
        postmortem.ShouldSatisfyAllConditions(
            () => completed.ShouldBeTrue(),
            () => postmortem.WorkerRunId.ShouldBe(RunId));
    }

    [Theory]
    [InlineData("requested")]
    [InlineData("claimed")]
    [InlineData("running")]
    public void WhenFailedFromAStatusThatHasNotEnded_HasEndedWithTheCategory(string from)
    {
        // Arrange
        Postmortem postmortem = from switch
        {
            "requested" => Requested(),
            "claimed" => Claimed(),
            _ => Running(),
        };

        // Act
        bool failed = postmortem.Fail(RunId, "timed_out");

        // Assert
        postmortem.ShouldSatisfyAllConditions(
            () => failed.ShouldBeTrue(),
            () => postmortem.Status.ShouldBe(PostmortemStatus.Failed),
            () => postmortem.FailureCategory.ShouldBe("timed_out"),
            () => postmortem.WorkerRunId.ShouldBe(RunId),
            () => postmortem.IntegrationEvents.ShouldHaveSingleItem()
                .ShouldBe(new PostmortemStatusChanged(IssueId, "failed", FinishedAt)));
    }

    [Fact]
    public void WhenDropped_IsSkippedBecauseTheIssueWasRemoved()
    {
        // Arrange
        Postmortem postmortem = Requested();

        // Act
        bool dropped = postmortem.Drop();

        // Assert
        postmortem.ShouldSatisfyAllConditions(
            () => dropped.ShouldBeTrue(),
            () => postmortem.Status.ShouldBe(PostmortemStatus.Skipped),
            () => postmortem.SkippedReason.ShouldBe(PostmortemSkippedReason.IssueRemoved),
            () => postmortem.IntegrationEvents.ShouldHaveSingleItem()
                .ShouldBe(new PostmortemStatusChanged(IssueId, "skipped", FinishedAt)));
    }

    [Theory]
    [MemberData(nameof(EndedRecords))]
    public void OnceEnded_EveryTransitionReturnsFalseAndChangesNothing(string kind)
    {
        // Arrange
        Postmortem postmortem = Ended(kind);
        (PostmortemStatus Status, PostmortemSkippedReason? Reason, string? Category, Guid? Run) before =
            (postmortem.Status, postmortem.SkippedReason, postmortem.FailureCategory, postmortem.WorkerRunId);

        // Act
        bool[] results =
        [
            postmortem.Claim(Guid.NewGuid()),
            postmortem.Start(Guid.NewGuid()),
            postmortem.Complete(Guid.NewGuid()),
            postmortem.Fail(Guid.NewGuid(), "container_error"),
            postmortem.Drop(),
        ];

        // Assert
        postmortem.ShouldSatisfyAllConditions(
            () => results.ShouldAllBe(applied => !applied),
            () => (postmortem.Status, postmortem.SkippedReason, postmortem.FailureCategory, postmortem.WorkerRunId).ShouldBe(before),
            () => postmortem.IntegrationEvents.ShouldBeEmpty());
    }
}
