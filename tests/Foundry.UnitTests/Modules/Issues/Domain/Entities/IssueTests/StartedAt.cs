using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Workers.Contracts;
using Foundry.Testing;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Domain.Entities.IssueTests;

/// <summary>
/// An issue is started at its first claim of any run kind, and keeps that moment through every later transition.
/// </summary>
public sealed class StartedAt
{
    private static readonly DateTimeOffset DetectedAt = new(2026, 11, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset FirstClaim = new(2026, 11, 2, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Later = new(2026, 11, 3, 9, 0, 0, TimeSpan.Zero);

    private static IssueBuilder Builder() => new IssueBuilder().WithDetectedAt(DetectedAt).WithTransitionedAt(FirstClaim);

    [Fact]
    public void WhenDetected_ItIsNotStarted()
    {
        // Act
        DetectedIssue detected = Builder().Detected();

        // Assert
        detected.StartedAt.ShouldBeNull();
    }

    [Fact]
    public void WhenQueuedForTriage_ItIsNotStarted()
    {
        // Act
        TriageQueuedIssue queued = Builder().TriageQueued();

        // Assert
        queued.StartedAt.ShouldBeNull();
    }

    [Fact]
    public void WhenBlockedBeforeTriage_ItIsNotStarted()
    {
        // Act
        TriageBlockedIssue blocked = Builder().TriageBlocked([2]);

        // Assert
        blocked.StartedAt.ShouldBeNull();
    }

    [Fact]
    public void WhenFirstClaimedForTriage_ItIsStartedAtTheClaimTime()
    {
        // Arrange
        TriageQueuedIssue queued = Builder().TriageQueued();

        // Act
        TriageInProgressIssue triaging = queued.Claim(WorkerRunId.New(), Later);

        // Assert
        triaging.StartedAt.ShouldBe(Later);
    }

    [Fact]
    public void WhenClaimedForImplement_ItKeepsItsFirstClaimTime()
    {
        // Arrange
        FreshQueuedIssue queued = Builder().FreshQueued();

        // Act
        InProgressIssue inProgress = queued.Claim(WorkerRunId.New(), Later);

        // Assert
        inProgress.StartedAt.ShouldBe(FirstClaim);
    }

    [Fact]
    public void WhenClaimedForRevision_ItKeepsItsFirstClaimTime()
    {
        // Arrange
        RevisionQueuedIssue queued = Builder().RevisionQueued();

        // Act
        RevisionInProgressIssue inProgress = queued.Claim(WorkerRunId.New(), Later);

        // Assert
        inProgress.StartedAt.ShouldBe(FirstClaim);
    }

    [Fact]
    public void WhenClaimedForReview_ItKeepsItsFirstClaimTime()
    {
        // Arrange
        ReviewQueuedIssue queued = Builder().ReviewQueued();

        // Act
        ReviewInProgressIssue inProgress = queued.Claim(WorkerRunId.New(), Later);

        // Assert
        inProgress.StartedAt.ShouldBe(FirstClaim);
    }

    [Fact]
    public void WhenRetriedAndClaimedForContinuation_ItKeepsItsFirstClaimTime()
    {
        // Arrange
        ContinuationQueuedIssue queued = Builder().ContinuableFailed().Retry(Later);

        // Act
        InProgressIssue inProgress = queued.Claim(WorkerRunId.New(), Later.AddHours(1));

        // Assert
        inProgress.StartedAt.ShouldBe(FirstClaim);
    }

    [Fact]
    public void WhenItFailsAndIsRequeued_ItKeepsItsFirstClaimTime()
    {
        // Act
        FreshQueuedIssue requeued = Builder().Failed().Retry(Later);

        // Assert
        requeued.StartedAt.ShouldBe(FirstClaim);
    }

    [Fact]
    public void WhenCompleted_ItKeepsItsFirstClaimTime()
    {
        // Act
        CompletedIssue completed = Builder().WithCompletedAt(Later).Merged();

        // Assert
        completed.StartedAt.ShouldBe(FirstClaim);
    }
}
