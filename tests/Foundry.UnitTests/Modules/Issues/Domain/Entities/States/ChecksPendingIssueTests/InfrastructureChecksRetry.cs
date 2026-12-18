using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.Events;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;
using Foundry.Testing;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Domain.Entities.States.ChecksPendingIssueTests;

/// <summary>
/// A red verdict whose failing checks are all infrastructure failures retries the failing CI jobs once per head
/// before it goes to review.
/// </summary>
public sealed class InfrastructureChecksRetry
{
    private const string RedHead = "4f2c9e1a7b3d5f6e8a0c2b4d6f8e0a1c3b5d7f9e";
    private const string MovedHead = "9a8b7c6d5e4f3a2b1c0d9e8f7a6b5c4d3e2f1a0b";

    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    private static readonly IReadOnlyList<FailingCheck> InfrastructureFailing =
    [
        new FailingCheck("ci/build", "unknown_failure", "https://gitlab.com/owner/repo/-/jobs/2", IsInfrastructureFailure: true),
    ];

    private static readonly IReadOnlyList<FailingCheck> FixableFailing =
    [
        new FailingCheck("ci/build", "script_failure", "https://gitlab.com/owner/repo/-/jobs/3"),
    ];

    [Fact]
    public void CanRetryInfrastructureFor_WithNoRetrySpent_IsTrue()
    {
        // Arrange
        ChecksPendingIssue checksPending = new IssueBuilder().ChecksPending();

        // Act
        bool canRetry = checksPending.CanRetryInfrastructureFor(RedHead);

        // Assert
        canRetry.ShouldBeTrue();
    }

    [Fact]
    public void CanRetryInfrastructureFor_IsFalseOnlyForTheSpentHead()
    {
        // Arrange
        ChecksPendingIssue retried = new IssueBuilder().ChecksPending().RecordInfrastructureChecksRetried(RedHead, Now);

        // Act
        bool onSpentHead = retried.CanRetryInfrastructureFor(RedHead);
        bool onMovedHead = retried.CanRetryInfrastructureFor(MovedHead);

        // Assert
        retried.ShouldSatisfyAllConditions(
            () => onSpentHead.ShouldBeFalse(),
            () => onMovedHead.ShouldBeTrue());
    }

    [Fact]
    public void RecordInfrastructureChecksRetried_StaysInTheGateWithTheRetrySpentAndTheClockRestarted()
    {
        // Arrange
        ChecksPendingIssue checksPending = new IssueBuilder().ChecksPending();
        DateTimeOffset retriedAt = Now.AddMinutes(30);

        // Act
        ChecksPendingIssue retried = checksPending.RecordInfrastructureChecksRetried(RedHead, retriedAt);

        // Assert
        retried.ShouldSatisfyAllConditions(
            () => retried.InfrastructureChecksRetryHeadSha.ShouldBe(RedHead),
            () => retried.ChecksRetriedAt.ShouldBe(retriedAt),
            () => retried.EnteredChecksPendingAt.ShouldBe(retriedAt),
            () => retried.Id.ShouldBe(checksPending.Id),
            () => retried.PullRequestUrl.ShouldBe(checksPending.PullRequestUrl),
            () => retried.BranchName.ShouldBe(checksPending.BranchName));
    }

    [Fact]
    public void RecordInfrastructureChecksRetried_KeepsTheOwedRetry()
    {
        // Arrange
        ChecksPendingIssue owingRetry = OwingRetry();

        // Act
        ChecksPendingIssue retried = owingRetry.RecordInfrastructureChecksRetried(RedHead, Now);

        // Assert
        retried.OwedChecksRetryHeadSha.ShouldBe(RedHead);
    }

    [Fact]
    public void RecordChecksRetried_KeepsTheSpentInfrastructureRetry()
    {
        // Arrange
        ChecksPendingIssue infrastructureRetried = OwingRetry().RecordInfrastructureChecksRetried(RedHead, Now);

        // Act
        ChecksPendingIssue retried = infrastructureRetried.RecordChecksRetried(RedHead, Now);

        // Assert
        retried.InfrastructureChecksRetryHeadSha.ShouldBe(RedHead);
    }

    [Fact]
    public void RecordInfrastructureChecksRetried_RaisesChecksPendingAtTheRestartedClock()
    {
        // Arrange
        ChecksPendingIssue checksPending = new IssueBuilder().ChecksPending();
        DateTimeOffset retriedAt = Now.AddMinutes(30);

        // Act
        checksPending.RecordInfrastructureChecksRetried(RedHead, retriedAt);

        // Assert
        checksPending.DomainEvents.OfType<IssueChecksPending>().Single().EnteredChecksPendingAt.ShouldBe(retriedAt);
    }

    [Fact]
    public void RecordInfrastructureChecksRetried_OnTheSpentHead_Throws()
    {
        // Arrange
        ChecksPendingIssue retried = new IssueBuilder().ChecksPending().RecordInfrastructureChecksRetried(RedHead, Now);

        // Act
        Action act = () => retried.RecordInfrastructureChecksRetried(RedHead, Now);

        // Assert
        act.ShouldThrow<InvalidOperationException>();
    }

    [Fact]
    public void WhenRetriedVerdictIsStillInfrastructureFailed_GoesToReview()
    {
        // Arrange
        ChecksPendingIssue retried = new IssueBuilder().ChecksPending().RecordInfrastructureChecksRetried(RedHead, Now);
        ChecksOutcome.InfrastructureFailed failed = new(InfrastructureFailing);

        retried.RecordPullRequestMarkedReady(retried.PullRequestUrl);

        // Act
        Issue next = retried.ResolveVerdict(failed, autoMerge: true, reviewPullRequests: false, RedHead, Now);

        // Assert
        next.ShouldBeOfType<ReviewIssue>().ChecksOutcome.ShouldBe(failed);
    }

    [Fact]
    public void WhenRetriedVerdictPassesWithAutoMerge_GoesToMergePending()
    {
        // Arrange
        ChecksPendingIssue retried = new IssueBuilder().ChecksPending().RecordInfrastructureChecksRetried(RedHead, Now);

        // Act
        Issue next = retried.ResolveVerdict(new ChecksOutcome.Passed(), autoMerge: true, reviewPullRequests: false, RedHead, Now);

        // Assert
        next.ShouldBeOfType<MergePendingIssue>();
    }

    [Fact]
    public void WhenRetriedVerdictHasAFixableFailure_QueuesAFix()
    {
        // Arrange
        ChecksPendingIssue retried = new IssueBuilder().ChecksPending().RecordInfrastructureChecksRetried(RedHead, Now);

        // Act
        Issue next = retried.ResolveVerdict(
            new ChecksOutcome.StillFailing(FixableFailing),
            autoMerge: true,
            reviewPullRequests: false,
            RedHead,
            Now);

        // Assert
        next.ShouldBeOfType<RevisionQueuedIssue>().Trigger.ShouldBeOfType<RevisionTrigger.FailedChecks>();
    }

    [Fact]
    public void WhenTheIssueReentersTheGateAfterAHeadMove_NoRetryIsSpent()
    {
        // Arrange
        ReviewIssue review = (ReviewIssue)new IssueBuilder()
            .ChecksPending()
            .RecordInfrastructureChecksRetried(RedHead, Now)
            .MarkedReady()
            .ResolveVerdict(new ChecksOutcome.InfrastructureFailed(InfrastructureFailing), false, false, RedHead, Now);

        // Act
        ChecksPendingIssue checksPending = review.RecheckAfterHeadMoved(Now);

        // Assert
        checksPending.ShouldSatisfyAllConditions(
            () => checksPending.InfrastructureChecksRetryHeadSha.ShouldBeNull(),
            () => checksPending.CanRetryInfrastructureFor(MovedHead).ShouldBeTrue());
    }

    private static ChecksPendingIssue OwingRetry() =>
        new IssueBuilder()
            .ChecksPending()
            .FixChecks(FixableFailing, Now, RedHead)
            .Claim(WorkerRunId.New(), Now)
            .MarkUnchangedRebasePending(Now, Now)
            .MarkChecksPending(new RebaseOutcome.UpToDate(), Now);
}
