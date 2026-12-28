using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.Events;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;
using Foundry.Testing;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Domain.Entities.States.ReviewIssueTests;

public sealed class ReviseForConflict
{
    private const string VerifiedHead = "0123456789abcdef0123456789abcdef01234567";

    private static readonly DateTimeOffset Now = new(2026, 12, 15, 10, 0, 0, TimeSpan.Zero);

    private static readonly FailingCheck ScriptFailure = new("build", "failure", "https://ci.example/build");

    /// <summary>
    /// A review issue that reached review after <paramref name="conflicts"/> conflict-fix revisions whose rebase
    /// still conflicted at the gate, so its counter was carried rather than reset.
    /// </summary>
    private static ReviewIssue ReviewAfterConflicts(int conflicts) =>
        new IssueBuilder()
            .RebasePendingAfterConflicts(conflicts)
            .MarkChecksPending(new RebaseOutcome.Conflict(), Now)
            .ToReviewMarkedReady(new ChecksOutcome.Passed(), VerifiedHead, Now);

    [Fact]
    public void WhenTheHeadMatches_QueuesARebaseConflictRevisionOnTheBranch()
    {
        // Arrange
        ReviewIssue review = new IssueBuilder().WithVerifiedHeadSha(VerifiedHead).Review();

        // Act
        RevisionQueuedIssue? queued = review.ReviseForConflict(VerifiedHead, Now);

        // Assert
        queued.ShouldNotBeNull().ShouldSatisfyAllConditions(
            q => q.Id.ShouldBe(review.Id),
            q => q.BranchName.ShouldBe(review.BranchName),
            q => q.PullRequestUrl.ShouldBe(review.PullRequestUrl),
            q => q.EnteredStateAt.ShouldBe(Now),
            q => q.Trigger.ShouldBeOfType<RevisionTrigger.RebaseConflict>(),
            q => q.TransitionCause.ShouldBe("rebase_conflict"),
            q => q.PriorFeedbackCutoffAt.ShouldBe(review.FeedbackCutoffAt),
            q => q.Round.ShouldBe(review.Round + 1),
            q => q.HasPersonFeedback.ShouldBe(review.HasPersonFeedback),
            q => q.DemandEscalated.ShouldBe(review.DemandEscalated));
    }

    [Fact]
    public void WhenTheHeadMatches_RaisesIssueRevisionQueued()
    {
        // Arrange
        ReviewIssue review = new IssueBuilder().WithVerifiedHeadSha(VerifiedHead).Review();

        // Act
        review.ReviseForConflict(VerifiedHead, Now);

        // Assert
        review.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<IssueRevisionQueued>();
    }

    [Fact]
    public void WhenBelowTheCap_CountsTheConflictAttempt()
    {
        // Arrange
        ReviewIssue review = ReviewAfterConflicts(1);

        // Act
        RevisionQueuedIssue? queued = review.ReviseForConflict(VerifiedHead, Now);

        // Assert
        queued.ShouldNotBeNull().RebaseConflictAttempts.ShouldBe(2);
    }

    [Fact]
    public void WhenTheChecksFixBudgetWasSpent_StartsAFreshBudget()
    {
        // Arrange
        ReviewIssue review = new IssueBuilder()
            .WithFailingChecks([ScriptFailure])
            .ChecksPendingAtCap()
            .ToReviewMarkedReady(new ChecksOutcome.StillFailing([ScriptFailure]), VerifiedHead, Now);

        // Act
        RevisionQueuedIssue? queued = review.ReviseForConflict(VerifiedHead, Now);

        // Assert
        queued.ShouldNotBeNull().ChecksFixAttempts.ShouldBe(0);
    }

    [Fact]
    public void WhenABeforeReadyRoundWasSpent_StartsTheRoundsAgain()
    {
        // Arrange
        ReviewIssue review = (ReviewIssue)new IssueBuilder().WithVerifiedHeadSha(VerifiedHead).RebasePendingBeforeReady()
            .MarkedReady()
            .ResolveRebase(new RebaseOutcome.Disabled(), Now);

        // Act
        RevisionQueuedIssue? queued = review.ReviseForConflict(VerifiedHead, Now);

        // Assert
        queued.ShouldNotBeNull().BeforeReadyRounds.ShouldBe(0);
    }

    [Fact]
    public void WhenClaimed_TheRevisionRunCarriesTheCountedAttempt()
    {
        // Arrange
        ReviewIssue review = new IssueBuilder().WithVerifiedHeadSha(VerifiedHead).Review();
        RevisionQueuedIssue queued = review.ReviseForConflict(VerifiedHead, Now).ShouldNotBeNull();

        // Act
        RevisionInProgressIssue inProgress = queued.Claim(WorkerRunId.New(), Now);

        // Assert
        inProgress.ShouldSatisfyAllConditions(
            i => i.Trigger.ShouldBeOfType<RevisionTrigger.RebaseConflict>(),
            i => i.RebaseConflictAttempts.ShouldBe(1));
    }

    [Fact]
    public void WhenThePullRequestHeadMovedSinceTheCheck_ReturnsNull()
    {
        // Arrange
        ReviewIssue review = new IssueBuilder().WithVerifiedHeadSha(VerifiedHead).Review();

        // Act
        RevisionQueuedIssue? queued = review.ReviseForConflict("fedcba9876543210fedcba9876543210fedcba98", Now);

        // Assert
        queued.ShouldSatisfyAllConditions(
            () => queued.ShouldBeNull(),
            () => review.DomainEvents.ShouldBeEmpty());
    }

    [Fact]
    public void WhenTheVerifiedHeadIsUnknown_ReturnsNull()
    {
        // Arrange
        ReviewIssue review = new IssueBuilder().WithVerifiedHeadSha(null).Review();

        // Act
        RevisionQueuedIssue? queued = review.ReviseForConflict(VerifiedHead, Now);

        // Assert
        queued.ShouldSatisfyAllConditions(
            () => queued.ShouldBeNull(),
            () => review.DomainEvents.ShouldBeEmpty());
    }

    [Fact]
    public void WhenTheConflictAttemptsReachedTheCap_ReturnsNull()
    {
        // Arrange
        ReviewIssue review = ReviewAfterConflicts(RebasePendingIssue.MaxRebaseConflictAttempts);

        // Act
        RevisionQueuedIssue? queued = review.ReviseForConflict(VerifiedHead, Now);

        // Assert
        queued.ShouldSatisfyAllConditions(
            () => queued.ShouldBeNull(),
            () => review.RebaseConflictAttempts.ShouldBe(RebasePendingIssue.MaxRebaseConflictAttempts),
            () => review.DomainEvents.ShouldBeEmpty());
    }
}
