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
/// A red verdict within the fix budget reruns the failing CI jobs once per head before it starts a fix run.
/// </summary>
public sealed class ChecksRetryBeforeFix
{
    private const string RedHead = "4f2c9e1a7b3d5f6e8a0c2b4d6f8e0a1c3b5d7f9e";
    private const string MovedHead = "9a8b7c6d5e4f3a2b1c0d9e8f7a6b5c4d3e2f1a0b";

    private static readonly DateTimeOffset Now = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

    private static readonly IReadOnlyList<FailingCheck> FixableFailing =
    [
        new FailingCheck("ci/build", "failure", "https://github.com/owner/repo/actions/runs/1/job/3"),
    ];

    [Fact]
    public void CanRetryBeforeFixFor_WithNoRerunSpent_IsTrue()
    {
        // Arrange
        ChecksPendingIssue checksPending = new IssueBuilder().ChecksPending();

        // Act
        bool canRetry = checksPending.CanRetryBeforeFixFor(RedHead);

        // Assert
        canRetry.ShouldBeTrue();
    }

    [Fact]
    public void CanRetryBeforeFixFor_IsFalseOnlyForTheSpentHead()
    {
        // Arrange
        ChecksPendingIssue retried = new IssueBuilder().ChecksPending().RecordFixChecksRetried(RedHead, Now);

        // Act
        bool onSpentHead = retried.CanRetryBeforeFixFor(RedHead);
        bool onMovedHead = retried.CanRetryBeforeFixFor(MovedHead);

        // Assert
        retried.ShouldSatisfyAllConditions(
            () => onSpentHead.ShouldBeFalse(),
            () => onMovedHead.ShouldBeTrue());
    }

    [Fact]
    public void RecordFixChecksRetried_StaysInTheGateWithTheRerunSpentAndTheClockRestarted()
    {
        // Arrange
        ChecksPendingIssue checksPending = new IssueBuilder().ChecksPending();
        DateTimeOffset retriedAt = Now.AddMinutes(30);

        // Act
        ChecksPendingIssue retried = checksPending.RecordFixChecksRetried(RedHead, retriedAt);

        // Assert
        retried.ShouldSatisfyAllConditions(
            () => retried.FixChecksRetryHeadSha.ShouldBe(RedHead),
            () => retried.ChecksRetriedAt.ShouldBe(retriedAt),
            () => retried.EnteredChecksPendingAt.ShouldBe(retriedAt),
            () => retried.Id.ShouldBe(checksPending.Id),
            () => retried.PullRequestUrl.ShouldBe(checksPending.PullRequestUrl),
            () => retried.BranchName.ShouldBe(checksPending.BranchName));
    }

    [Fact]
    public void RecordFixChecksRetried_LeavesTheFixBudgetUnspent()
    {
        // Arrange
        ChecksPendingIssue checksPending = new IssueBuilder().ChecksPending();

        // Act
        ChecksPendingIssue retried = checksPending.RecordFixChecksRetried(RedHead, Now);

        // Assert
        retried.ShouldSatisfyAllConditions(
            () => retried.ChecksFixAttempts.ShouldBe(checksPending.ChecksFixAttempts),
            () => retried.DemandEscalated.ShouldBe(checksPending.DemandEscalated));
    }

    [Fact]
    public void RecordFixChecksRetried_KeepsTheSpentInfrastructureRetry()
    {
        // Arrange
        ChecksPendingIssue infrastructureRetried = new IssueBuilder()
            .ChecksPending()
            .RecordInfrastructureChecksRetried(RedHead, Now);

        // Act
        ChecksPendingIssue retried = infrastructureRetried.RecordFixChecksRetried(RedHead, Now);

        // Assert
        retried.InfrastructureChecksRetryHeadSha.ShouldBe(RedHead);
    }

    [Fact]
    public void RecordInfrastructureChecksRetried_KeepsTheSpentRerunBeforeFix()
    {
        // Arrange
        ChecksPendingIssue fixRetried = new IssueBuilder().ChecksPending().RecordFixChecksRetried(RedHead, Now);

        // Act
        ChecksPendingIssue retried = fixRetried.RecordInfrastructureChecksRetried(RedHead, Now);

        // Assert
        retried.FixChecksRetryHeadSha.ShouldBe(RedHead);
    }

    [Fact]
    public void RecordChecksRetried_KeepsTheSpentRerunBeforeFix()
    {
        // Arrange
        ChecksPendingIssue owingRetry = OwingRetry();
        ChecksPendingIssue fixRetried = owingRetry.RecordFixChecksRetried(MovedHead, Now);

        // Act
        ChecksPendingIssue retried = fixRetried.RecordChecksRetried(RedHead, Now);

        // Assert
        retried.FixChecksRetryHeadSha.ShouldBe(MovedHead);
    }

    [Fact]
    public void RecordFixChecksRetried_KeepsTheOwedRetry()
    {
        // Arrange
        ChecksPendingIssue owingRetry = OwingRetry();

        // Act
        ChecksPendingIssue retried = owingRetry.RecordFixChecksRetried(MovedHead, Now);

        // Assert
        retried.OwedChecksRetryHeadSha.ShouldBe(RedHead);
    }

    [Fact]
    public void RecordFixChecksRetried_RaisesChecksPendingAtTheRestartedClock()
    {
        // Arrange
        ChecksPendingIssue checksPending = new IssueBuilder().ChecksPending();
        DateTimeOffset retriedAt = Now.AddMinutes(30);

        // Act
        checksPending.RecordFixChecksRetried(RedHead, retriedAt);

        // Assert
        checksPending.DomainEvents.OfType<IssueChecksPending>().Single().EnteredChecksPendingAt.ShouldBe(retriedAt);
    }

    [Fact]
    public void RecordFixChecksRetried_OnTheSpentHead_Throws()
    {
        // Arrange
        ChecksPendingIssue retried = new IssueBuilder().ChecksPending().RecordFixChecksRetried(RedHead, Now);

        // Act
        Action act = () => retried.RecordFixChecksRetried(RedHead, Now);

        // Assert
        act.ShouldThrow<InvalidOperationException>();
    }

    [Fact]
    public void WhenRerunVerdictPassesWithAutoMerge_GoesToMergePending()
    {
        // Arrange
        ChecksPendingIssue retried = new IssueBuilder().ChecksPending().RecordFixChecksRetried(RedHead, Now);

        // Act
        Issue next = retried.ResolveVerdict(new ChecksOutcome.Passed(), autoMerge: true, reviewPullRequests: false, RedHead, Now);

        // Assert
        next.ShouldBeOfType<MergePendingIssue>();
    }

    [Fact]
    public void WhenRerunVerdictIsStillFailing_QueuesAFix()
    {
        // Arrange
        ChecksPendingIssue retried = new IssueBuilder().ChecksPending().RecordFixChecksRetried(RedHead, Now);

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
    public void WhenTheIssueReentersTheGateAfterAHeadMove_NoRerunIsSpent()
    {
        // Arrange
        ReviewIssue review = (ReviewIssue)new IssueBuilder()
            .ChecksPending()
            .RecordFixChecksRetried(RedHead, Now)
            .MarkedReady()
            .ResolveVerdict(new ChecksOutcome.Unfinished(), false, false, RedHead, Now);

        // Act
        ChecksPendingIssue checksPending = review.RecheckAfterHeadMoved(Now);

        // Assert
        checksPending.ShouldSatisfyAllConditions(
            () => checksPending.FixChecksRetryHeadSha.ShouldBeNull(),
            () => checksPending.CanRetryBeforeFixFor(MovedHead).ShouldBeTrue());
    }

    private static ChecksPendingIssue OwingRetry() =>
        new IssueBuilder()
            .ChecksPending()
            .FixChecks(FixableFailing, Now, RedHead)
            .Claim(WorkerRunId.New(), Now)
            .MarkUnchangedRebasePending(Now, Now)
            .MarkChecksPending(new RebaseOutcome.UpToDate(), Now);
}
